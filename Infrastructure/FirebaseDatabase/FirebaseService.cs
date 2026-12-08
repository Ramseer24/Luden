using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Infrastructure.FirebaseDatabase;

//класс для общения с бдшкой напрямую
public class FirebaseService
{
    private readonly string _databaseUrl;
    private readonly string _secretToken;
    private readonly HttpClient _httpClient;
    private readonly string? _localDatabase;
    private static readonly SemaphoreSlim _localLock = new(1, 1);

    public FirebaseService()
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var localDirectory = Environment.GetEnvironmentVariable("LUDEN_LOCAL_DATA_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(localDirectory))
        {
            Directory.CreateDirectory(localDirectory);
            _localDatabase = Path.Combine(localDirectory, "database.json");
            _databaseUrl = string.Empty;
            _secretToken = string.Empty;
            return;
        }
        var configPath = Environment.GetEnvironmentVariable("LUDEN_FIREBASE_CONFIG")
            ?? Path.Combine(Directory.GetCurrentDirectory(), ".local", "firebase.config.json");
        var json = File.ReadAllText(configPath);
        var config = JsonSerializer.Deserialize<FirebaseConfig>(json);

        //получение ссылки из джсона
        _databaseUrl = config?.DatabaseUrl?.TrimEnd('/') ?? throw new Exception("Missing databaseUrl in config");
        _secretToken = config?.SecretToken ?? throw new Exception("Missing secretToken in config");

    }

    //главный метод для контакта с бдшкой
    public async Task<FirebaseResult> SendAsync(string path, HttpMethod method, object? data = null)
    {
        if (_localDatabase != null) return await SendLocalAsync(path, method, data);
        //var url = $"{_databaseUrl}/{path}.json";
        var url = $"{_databaseUrl}/{path}.json?auth={_secretToken}"; //формируем юрл для запроса на бд с токеном
        var body = data != null ? JsonSerializer.Serialize(data, JsonOptions.Default) : "{}"; //формируем джсон на отправку
        var request = new HttpRequestMessage(method, url) //формируем пакет с готовой джсон + с юрл
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        try
        {
            var response = await _httpClient.SendAsync(request); //отправляет готовый пакет
            var json = await response.Content.ReadAsStringAsync(); //ждем результатов

            return new FirebaseResult //возвращаем результат куда надо
            {
                IsSuccess = response.IsSuccessStatusCode,
                Message = response.IsSuccessStatusCode ? "Success" : $"Error {response.StatusCode}",
                RawJson = json
            };
        }
        catch (Exception ex)
        {
            return new FirebaseResult { IsSuccess = false, Message = ex.Message };
        }
    }

    public Task<T> ReadLocalAsync<T>(Func<JsonObject, T> read) => AccessLocalAsync(read, write: false);

    public Task<T> UpdateLocalAsync<T>(Func<JsonObject, T> update) => AccessLocalAsync(update, write: true);

    private async Task<T> AccessLocalAsync<T>(Func<JsonObject, T> operation, bool write)
    {
        if (_localDatabase == null)
            throw new InvalidOperationException("This operation requires the local database.");

        await _localLock.WaitAsync();
        try
        {
            var root = JsonNode.Parse(await File.ReadAllTextAsync(_localDatabase))!.AsObject();
            var result = operation(root);
            if (write)
            {
                var temporary = _localDatabase + ".tmp";
                await File.WriteAllTextAsync(temporary, root.ToJsonString());
                File.Move(temporary, _localDatabase, overwrite: true);
            }
            return result;
        }
        finally { _localLock.Release(); }
    }

    private async Task<FirebaseResult> SendLocalAsync(string path, HttpMethod method, object? data)
    {
        await _localLock.WaitAsync();
        try
        {
            var root = File.Exists(_localDatabase)
                ? JsonNode.Parse(await File.ReadAllTextAsync(_localDatabase!))!.AsObject()
                : new JsonObject();
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) throw new ArgumentException("A collection path is required.");
            JsonNode? value = root;
            if (method == HttpMethod.Get)
            {
                foreach (var part in parts) value = value?[part];
            }
            else
            {
                var parent = root;
                for (int q = 0; q < parts.Length - 1; q++)
                {
                    if (parent[parts[q]] == null) parent[parts[q]] = new JsonObject();
                    parent = parent[parts[q]]!.AsObject();
                }
                var key = parts[^1];
                if (method == HttpMethod.Delete) parent.Remove(key);
                else if (method == HttpMethod.Put) parent[key] = JsonSerializer.SerializeToNode(data, JsonOptions.Default);
                else throw new NotSupportedException("Unsupported local database operation.");
                value = parent[key];
                var temporary = _localDatabase + ".tmp";
                await File.WriteAllTextAsync(temporary, root.ToJsonString());
                File.Move(temporary, _localDatabase!, overwrite: true);
            }
            return new FirebaseResult { IsSuccess = true, Message = "Success", RawJson = value?.ToJsonString() ?? "null" };
        }
        finally { _localLock.Release(); }
    }

    public async Task<FirebaseResult> GetAsync(string path)
    {
        return await SendAsync(path, HttpMethod.Get);
    }

    public async Task<FirebaseResult> PostAsync(string path, object data)
    {
        return await SendAsync(path, HttpMethod.Post, data);
    }

    public async Task<FirebaseResult> PutAsync(string path, object data)
    {
        return await SendAsync(path, HttpMethod.Put, data);
    }

    public async Task<FirebaseResult> DeleteAsync(string path)
    {
        return await SendAsync(path, HttpMethod.Delete);
    }

    private class FirebaseConfig
    {
        public string DatabaseUrl { get; set; }
        public string SecretToken { get; set; }
    }
}
