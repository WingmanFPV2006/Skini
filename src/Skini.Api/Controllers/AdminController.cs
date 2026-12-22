using Microsoft.AspNetCore.Mvc;
using Skini.Common;
using Skini.Core;
using Microsoft.AspNetCore.Authorization;

namespace Skini.Api.Controllers;

[Route("api/admin")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminController(FileProvider files, AuditProvider audit) : ActorController
{
    [HttpGet("storage")]
    public Task<StorageDto> Storage(CancellationToken ct) => files.UsageAsync(ActorId, ct);
    [HttpGet("events")]
    public Task<IReadOnlyList<AuditDto>> Events(string? code, DateTime? before, CancellationToken ct)
        => audit.ListAsync(ActorId, code, before, ct);
}
