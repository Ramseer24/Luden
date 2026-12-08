# Local Luden API

For the existing GitHub Pages frontend, double-click `../Start-Luden.cmd` in the project root. It runs this API launcher, waits for readiness, and opens the published store in the default browser. See `../README-Luden.md`.

Requires .NET SDK 9 or newer and PowerShell 7. Run these commands in this directory:

```powershell
pwsh -File ./Initialize-LocalData.ps1
pwsh -File ./Start-LocalApi.ps1
```

The API listens only at `http://127.0.0.1:5195/api`; readiness is checked at `/health`. The server runs in a hidden Production process. There is no operating system autostart. Subsequent starts preserve the current database. Use `-NoBuild` only after a successful build.

To stop:

```powershell
pwsh -File ./Stop-LocalApi.ps1
```

`Initialize-LocalData.ps1` normally seeds a two-game demo catalog without network access. The launcher initializes it automatically when the local database is missing. To import the Firebase catalog instead, run `pwsh -File ./Initialize-LocalData.ps1 -FromFirebase` before the first launch. That mode reads only products, product image metadata and regions. Keep its private configuration in the ignored `.local/firebase.config.json` or set `LUDEN_FIREBASE_CONFIG` to its path. Both modes preserve an existing local database.

All later registration, profile changes, favorites, product administration and uploaded images persist in `.local/database/database.json` using atomic file replacement. The server defaults to this local database and refuses to start when it is missing. The snapshot origin and cover sources are recorded in `.local/seed-manifest.json`.

Two local test accounts, User and Admin, are generated during initialization. Their random credentials are in `.local/qa-accounts.json`. The JWT signing key is generated in `appsettings.Local.json` on first start. Both files and all `.local/` state are ignored by Git. Do not publish them. API logs and the process ID are also stored in `.local/`.

CORS permits `http://localhost:5173`, `http://127.0.0.1:5173` and `https://timbuhtuk.github.io`. The frontend API setting is `http://127.0.0.1:5195/api`. A GitHub Pages page can use this address only from the computer running the API and subject to its browser's local network permission.

Ordinary users can read and update their own profile and favorites. Account listing/deletion, product writes and product file uploads require Admin. Administrators can also shop and view their own library.

The local storefront uses the LR1 flow under `/api`. Its server-side cart holds one copy per game. Creating an order records the price and currency, and starting payment returns `PROCESSING`. The demo adapter defaults to approving payments. Set `DemoPayment__Outcome=decline-first` before starting the API to decline the first attempt for each order and approve a retry, or use `decline` to decline all attempts. The same order can be retried after a decline. The buyer's library is derived from their paid and completed orders. Removing a game from the catalog preserves existing purchases.

The authenticated `POST /api/checkout/demo` remains available to existing clients. It applies the one-copy and ownership rules, creates the paid order and demo keys atomically, and returns the original order when the same account repeats a request ID. The LR1 flow uses no bonus deductions and neither local checkout route contacts a payment provider.

Run `node verification/test-store-contract.mjs` after a successful Release build to check the LR1 API against an isolated database, including a restart during payment.

Run `pwsh -File ./verification/Test-DemoCheckout.ps1` after a successful Release build to check this flow on an isolated local database and port 5196, including persistence after a restart. Results are saved under `.local/`.

Image uploads accept actual PNG, JPEG, GIF or WebP signatures, up to 10 MB (avatars up to 5 MB), and use a canonical image extension. Local account changes and uploads survive a server restart.
