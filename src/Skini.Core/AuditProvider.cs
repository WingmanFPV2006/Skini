using Microsoft.EntityFrameworkCore;
using Skini.Common;
using Skini.Data.Repositories;

namespace Skini.Core;

public sealed class AuditProvider(SkiniRepositoryFactory factory)
{
    public async Task<IReadOnlyList<AuditDto>> ListAsync(long actorId, string? code, DateTime? before,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.Admin(db, actorId, ct);
        if (before is { Kind: not DateTimeKind.Utc }) throw new DomainException(400, "Время должно быть UTC.");
        var query = db.Events.Query.AsNoTracking();
        if (code is not null) query = query.Where(x => x.EventCode == code);
        if (before is not null) query = query.Where(x => x.OccurredAt < before);
        return await query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.EventId).Take(100)
            .Select(x => new AuditDto(x.EventId, x.ActorId, x.SubjectEntryId, x.EventCode, x.OccurredAt)).ToListAsync(ct);
    }
}
