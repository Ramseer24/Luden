using Microsoft.AspNetCore.Http;

namespace Infrastructure.FileStorage;

public static class ImageUploadValidator
{
    public static string? GetExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ".png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 })) return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return ".gif";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
        return null;
    }

    public static bool IsSupported(IFormFile file)
    {
        using var stream = file.OpenReadStream();
        var header = new byte[12];
        var count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return GetExtension(header.AsSpan(0, count)) != null;
    }
}
