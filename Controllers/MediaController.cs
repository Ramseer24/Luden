using Application.Abstractions.Interfaces.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;

namespace LudenWebAPI.Controllers;

[ApiController]
[Route("api/media")]
public class MediaController(IFileStorageService storage) : ControllerBase
{
    [HttpGet("{**path}")]
    public async Task<IActionResult> Get(string path)
    {
        try
        {
            var bytes = await storage.GetFile(path);
            if (!new FileExtensionContentTypeProvider().TryGetContentType(path, out var type))
                type = "application/octet-stream";
            return File(bytes, type);
        }
        catch (FileNotFoundException) { return NotFound(); }
    }
}
