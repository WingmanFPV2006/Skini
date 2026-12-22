using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Skini.Common;
using Skini.Core;

namespace Skini.Api.Controllers;

[Route("api/entries")]
public sealed class EntriesController(EntryProvider entries, FileProvider files) : ActorController
{
    [HttpGet]
    public Task<EntryPage> List(string? kind, bool mine = false, string? search = null,
        DateTime? beforeTime = null, long? beforeId = null, CancellationToken ct = default)
        => entries.ListAsync(ActorId, kind, mine, search, beforeTime, beforeId, ct);

    [HttpGet("{id:long}")]
    public Task<EntryDto> Get(long id, CancellationToken ct) => entries.GetAsync(ActorId, id, ct);

    [HttpPost]
    public async Task<ActionResult<EntryDto>> Create(CreateEntryRequest request, CancellationToken ct)
    {
        var entry = await entries.CreateAsync(ActorId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = entry.Id }, entry);
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await entries.DeleteAsync(ActorId, id, ct);
        return NoContent();
    }

    [HttpPost("files")]
    [EnableRateLimiting("uploads")]
    [RequestSizeLimit(105906176)]
    [RequestFormLimits(MultipartBodyLengthLimit = 105906176)]
    public async Task<ActionResult<EntryDto>> Upload([FromForm] UploadRequest request, CancellationToken ct)
    {
        await using var stream = request.File.OpenReadStream();
        var entry = await files.UploadAsync(ActorId, stream, request.File.FileName, request.File.ContentType,
            request.Title, request.LifetimeHours, ct);
        return CreatedAtAction(nameof(Get), new { id = entry.Id }, entry);
    }

    [HttpGet("{id:long}/file")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var result = await files.DownloadAsync(ActorId, id, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(result.Stream, "application/octet-stream", result.Name);
    }
}

public sealed class UploadRequest
{
    public IFormFile File { get; set; } = null!;
    public string Title { get; set; } = "";
    public int? LifetimeHours { get; set; } = 24;
}
