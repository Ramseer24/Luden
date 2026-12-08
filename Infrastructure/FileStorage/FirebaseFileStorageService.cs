using Application.Abstractions.Interfaces.Services;
using Infrastructure.FirebaseDatabase;
using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace Infrastructure.FileStorage;

public class FirebaseFileStorageService(FirebaseService firebase, IHttpContextAccessor context) : IFileStorageService
{
    public async Task<string> SaveImageFileAsync(Stream stream, string fileName, string category = "image")
    {
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        if (memory.Length > 10 * 1024 * 1024)
            throw new ArgumentException("Image must not exceed 10MB.");
        var bytes = memory.ToArray();
        var extension = ImageUploadValidator.GetExtension(bytes)
            ?? throw new ArgumentException("Only PNG, JPEG, GIF and WebP images are supported.");
        var path = Guid.NewGuid().ToString("N") + extension;
        var result = await firebase.PutAsync("fileblobs/" + Path.GetFileNameWithoutExtension(path), Convert.ToBase64String(bytes));
        if (!result.IsSuccess)
            throw new IOException("Image storage is unavailable.");
        return path;
    }

    public async Task<string> SaveImageFileAsync(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        return await SaveImageFileAsync(stream, file.FileName);
    }

    public Task<string> SaveAudioFileAsync(IFormFile file) => throw new NotSupportedException();
    public Task<string> SaveVideoFileAsync(IFormFile file) => throw new NotSupportedException();

    public async Task<byte[]> GetFile(string path)
    {
        var key = Path.GetFileNameWithoutExtension(path);
        if (key.Length == 32 && Guid.TryParseExact(key, "N", out _))
        {
            var result = await firebase.GetAsync("fileblobs/" + key);
            if (!result.IsSuccess)
                throw new IOException("Image storage is unavailable.");
            var value = JsonSerializer.Deserialize<string>(result.RawJson ?? "null");
            if (value != null) return Convert.FromBase64String(value);
        }
        // Existing repository images remain available after restoring the API.
        var root = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads"));
        var local = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar)));
        if (local.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(local))
            return await File.ReadAllBytesAsync(local);
        throw new FileNotFoundException();
    }

    public async Task<bool> DeleteFile(string path)
    {
        var key = Path.GetFileNameWithoutExtension(path);
        if (!Guid.TryParseExact(key, "N", out _)) return false;
        return (await firebase.DeleteAsync("fileblobs/" + key)).IsSuccess;
    }

    public string GetPublicUrl(string path)
    {
        if (Uri.TryCreate(path, UriKind.Absolute, out var external) && external.Scheme == "https") return path;
        var request = context.HttpContext?.Request;
        return $"{request?.Scheme}://{request?.Host}/api/media/{string.Join('/', path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString))}";
    }
}
