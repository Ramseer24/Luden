import { strict as assert } from 'node:assert';
import { spawn } from 'node:child_process';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { mkdtemp, readFile, rm, rmdir, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const root = new URL('../', import.meta.url);
const directory = await mkdtemp(join(tmpdir(), 'luden-store-contract-'));
const database = join(directory, 'database.json');
const password = randomBytes(16).toString('hex');
const jwtKey = randomBytes(32).toString('hex');
const listener = createServer();
listener.listen(0, '127.0.0.1');
await once(listener, 'listening');
const origin = 'http://127.0.0.1:' + listener.address().port;
listener.close();
await once(listener, 'close');
let child;
let log = '';

async function request(path, status, { token, method = 'GET', body, headers = {} } = {}) {
    if (token) headers.Authorization = 'Bearer ' + token;
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const response = await fetch(origin + path, { method, headers, body: JSON.stringify(body) });
    const data = response.status === 204 ? undefined : await response.json();
    assert.equal(response.status, status, method + ' ' + path + ': ' + JSON.stringify(data));
    if (status >= 400) assert.equal(typeof data.error.code, 'string', path);
    return data;
}

async function start() {
    log = '';
    child = spawn('dotnet', ['bin/Release/net9.0/LudenWebAPI.dll', '--urls', origin], {
        cwd: root, windowsHide: true,
        env: {
            ...process.env, LUDEN_LOCAL_DATA_DIRECTORY: directory, Jwt__Key: jwtKey,
            DemoPayment__Outcome: 'decline-first', ASPNETCORE_ENVIRONMENT: 'Production',
        },
    });
    child.stdout.on('data', data => { log += data; });
    child.stderr.on('data', data => { log += data; });
    for (let q = 0; q < 70 && child.exitCode === null; q++) {
        if (await fetch(origin + '/health').then(r => r.ok, () => false)) return;
        await delay(100);
    }
    throw new Error('Test server did not start. ' + log);
}

async function stop() {
    if (!child || child.exitCode !== null || child.signalCode !== null) return;
    const exited = once(child, 'exit');
    child.kill();
    await exited;
}

async function orderStatus(id, token, status) {
    for (let q = 0; q < 30; q++) {
        const order = await request('/orders/' + id, 200, { token });
        if (order.status === status) return order;
        await delay(100);
    }
    throw new Error('Order did not reach ' + status);
}

try {
    await writeFile(database, JSON.stringify({
        users: { 10: {
            Id: 10, Username: 'Admin', Email: 'admin@example.test', Role: 'Admin',
            PasswordHash: createHash('sha256').update(password).digest('hex'),
        } },
        products: { 11: { Id: 11, Name: 'Legacy Game', Price: 40, Category: 'Puzzle', Description: '' } },
    }));
    await start();

    await request('/cart', 401);
    const account = { email: 'buyer@example.test', password, password_confirmation: password };
    await request('/auth/register', 422, { method: 'POST', body: { ...account, password: 'short' } });
    const session = await request('/api/auth/register', 201, { method: 'POST', body: account });
    assert.equal(session.account.role, 'Buyer');
    assert.equal(JSON.stringify(session).includes(password), false);
    const token = session.session.token;
    await request('/auth/register', 409, { method: 'POST', body: { ...account, email: ' BUYER@example.test ' } });
    await request('/auth/login', 401, { method: 'POST', body: { email: account.email, password: 'incorrect' } });
    const second = (await request('/auth/register', 201, {
        method: 'POST', body: { ...account, email: 'second@example.test' },
    })).session.token;
    const admin = (await request('/auth/login', 200, {
        method: 'POST', body: { email: 'admin@example.test', password },
    })).session.token;
    console.log('APP-01 registration, duplicate email, login, and session');

    const fields = { title: 'Star Quest', price_minor: 1599, currency: 'UAH', genres: ['Adventure', 'Action'] };
    await request('/games', 403, { method: 'POST', body: fields, token });
    const game = await request('/games', 201, { method: 'POST', body: fields, token: admin });
    const matched = await request('/games?query=star&genre=action', 200);
    assert.deepEqual(matched.map(x => x.id), [game.id]);
    assert.deepEqual(await request('/games?query=star&genre=puzzle', 200), []);
    assert.deepEqual((await request('/games/' + game.id, 200)).genres, ['Adventure', 'Action']);
    await request('/games?query=star&query=quest', 422);
    const yen = await request('/games', 201, { token: admin, method: 'POST', body: { ...fields, title: 'Yen Game', currency: 'JPY', price_minor: 101 } });
    const mixed = await request('/cart/items', 200, { token: second, method: 'POST', body: { game_id: yen.id } });
    assert.equal(mixed.total_minor, 101);
    assert.equal(mixed.items[0].currency, 'JPY');
    assert.equal(mixed.currency_digits, 0);
    assert.equal(mixed.items[0].currency_digits, 0);
    await request('/cart/items', 409, { token: second, method: 'POST', body: { game_id: game.id } });
    const companion = await request('/games', 201, { token: admin, method: 'POST', body: { ...fields, title: 'Companion Game', currency: 'JPY', price_minor: 210 } });
    await request('/cart/items', 200, { token: second, method: 'POST', body: { game_id: companion.id } });
    await request('/games/' + companion.id, 409, { token: admin, method: 'PATCH', body: { currency: 'UAH' } });
    assert.equal((await request('/cart', 200, { token: second })).total_minor, 311);
    console.log('APP-02 public details, AND filters, and empty results');

    await request('/orders', 409, { token, method: 'POST' });
    for (let q = 0; q < 2; q++) {
        const cart = await request('/cart/items', 200, { token, method: 'POST', body: { game_id: game.id } });
        assert.equal(cart.items.length, 1);
        assert.equal(cart.items[0].quantity, 1);
        assert.equal(cart.total_minor, 1599);
    }
    await request('/cart/items/' + game.id, 204, { token, method: 'DELETE' });
    await request('/orders', 409, { token, method: 'POST' });
    await request('/cart/items', 200, { token, method: 'POST', body: { game_id: game.id } });
    await request('/orders', 422, { token, method: 'POST', body: { status: 'PAID' } });
    const key = randomUUID();
    const draft = await request('/orders', 201, { token, method: 'POST', headers: { 'Idempotency-Key': key } });
    const repeated = await request('/orders', 201, { token, method: 'POST', headers: { 'Idempotency-Key': key } });
    assert.equal(repeated.id, draft.id);
    assert.equal(draft.status, 'PENDING');
    await request('/games/' + game.id, 200, { token: admin, method: 'PATCH', body: { price_minor: 1900 } });
    assert.equal((await request('/orders/' + draft.id, 200, { token })).total_minor, 1599);
    await request('/orders/' + draft.id, 404, { token: second });
    await request('/orders/' + draft.id + '/payment', 404, { token: second, method: 'POST' });
    await request('/orders/' + draft.id + '/payment', 422, { token, method: 'POST', body: { status: 'PAID' } });
    const pay = () => request('/orders/' + draft.id + '/payment', 202, { token, method: 'POST' });
    assert.equal((await pay()).status, 'PROCESSING');
    await request('/orders/' + draft.id + '/payment', 409, { token, method: 'POST' });
    assert.equal((await orderStatus(draft.id, token, 'DECLINED')).attempt_count, 1);
    assert.deepEqual(await request('/me/library', 200, { token }), []);
    await pay();
    await stop();
    await start();
    assert.equal((await orderStatus(draft.id, token, 'PAID')).attempt_count, 2);
    await request('/orders/' + draft.id + '/payment', 409, { token, method: 'POST' });
    await request('/cart/items', 409, { token, method: 'POST', body: { game_id: game.id } });
    assert.equal((await request('/cart', 200, { token })).items.length, 0);
    console.log('APP-03 single-copy cart, price snapshot, decline, restart during payment, and retry');

    const visible = await request('/me/library', 200, { token });
    assert.deepEqual(visible.map(x => x.id), [game.id]);
    assert.deepEqual(await request('/me/library', 200, { token: second }), []);
    const saved = JSON.parse(await readFile(database));
    assert.equal(Object.keys(saved.licenses).length, 1);
    const paid = Object.values(saved.bills)[0];
    const completion = await fetch(origin + '/api/Bill/' + paid.Id, {
        method: 'PUT', headers: { Authorization: 'Bearer ' + admin, 'Content-Type': 'application/json' },
        body: JSON.stringify({ id: paid.Id, currency: paid.Currency, status: 'Completed' }),
    });
    assert.equal(completion.status, 204);
    assert.equal((await request('/orders/' + draft.id, 200, { token })).status, 'COMPLETED');
    assert.deepEqual((await request('/me/library', 200, { token })).map(x => x.id), [game.id]);
    console.log('APP-04 owner-only library, one license, and access after completion');

    const path = '/games/' + game.id;
    await request(path, 422, { token: admin, method: 'PATCH', body: { title: 'Changed', price_minor: -1 } });
    assert.equal((await request(path, 200)).title, fields.title);
    await request(path, 422, { token: admin, method: 'PATCH', body: { role: 'Admin' } });
    const legacy = (await request('/games?query=legacy', 200))[0];
    await request('/cart/items', 200, { token: admin, method: 'POST', body: { game_id: legacy.id } });
    await request(path, 204, { token: admin, method: 'DELETE' });
    await request(path, 404);
    assert.deepEqual((await request('/me/library', 200, { token })).map(x => x.id), [game.id]);
    assert.equal((await readFile(database, 'utf8')).includes(password), false);
    console.log('APP-05 admin CRUD, atomic PATCH, archive after sale, and admin buyer access');
} finally {
    await stop();
    await rm(database, { force: true });
    await rm(database + '.tmp', { force: true });
    await rmdir(directory);
}
