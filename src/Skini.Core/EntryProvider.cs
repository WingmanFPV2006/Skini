using Microsoft.EntityFrameworkCore;
using Skini.Common;
using Skini.Data;
using Skini.Data.Repositories;

namespace Skini.Core;

public sealed class EntryProvider(SkiniRepositoryFactory factory, TimeProvider clock)
{
    public async Task<EntryDto> CreateAsync(long actorId, CreateEntryRequest request, CancellationToken ct = default)
    {
        Rules.Entry(request);
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = Rules.Expiry(request.LifetimeHours, now);
        await using var db = await factory.CreateAsync(ct);
        var actor = await Access.User(db, actorId, ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        var entry = new Entry { OwnerId = actorId, Kind = request.Kind.ToString().ToLowerInvariant(), Body = request.Body,
            Title = request.Title, CreatedAt = now, ExpiresAt = expires };
        db.Entries.Add(entry);
        await db.SaveChangesAsync(ct);
        Access.Event(db, "entry_created", now, actorId, entry.EntryId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new EntryDto(entry.EntryId, actorId, actor.DisplayName, entry.Kind, entry.Title, entry.Body,
            now, expires, null, null);
    }

    public async Task<EntryPage> ListAsync(long actorId, string? kind = null, bool mine = false, string? search = null,
        DateTime? beforeTime = null, long? beforeId = null, CancellationToken ct = default)
    {
        if (kind is not (null or "text" or "link" or "file")) throw new DomainException(400, "Неизвестный тип.");
        if (beforeTime.HasValue != beforeId.HasValue || (beforeTime.HasValue && beforeTime.Value.Kind != DateTimeKind.Utc))
            throw new DomainException(400, "Курсор состоит из времени UTC и ID записи.");
        if (search?.Length > 200) throw new DomainException(400, "Поисковый запрос длиннее 200 символов.");
        await using var db = await factory.CreateAsync(ct);
        await Access.User(db, actorId, ct);
        var query = Visible(db, clock.GetUtcNow().UtcDateTime).AsNoTracking();
        if (kind is not null) query = query.Where(x => x.Kind == kind);
        if (mine) query = query.Where(x => x.OwnerId == actorId);
        if (!string.IsNullOrEmpty(search))
        {
            var needle = search.ToLowerInvariant();
            query = query.Where(x => (x.Title + " " + (x.Body ?? "") + " " +
                (x.Attachment == null ? "" : x.Attachment.OriginalName)).ToLower().Contains(needle));
        }
        if (beforeTime is not null)
            query = query.Where(x => x.CreatedAt < beforeTime || (x.CreatedAt == beforeTime && x.EntryId < beforeId));
        var rows = await Project(query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.EntryId)).Take(21).ToListAsync(ct);
        var more = rows.Count > 20;
        var items = rows.Take(20).ToList();
        return new EntryPage(items, more ? items[^1].CreatedAt : null, more ? items[^1].Id : null);
    }

    public async Task<EntryDto> GetAsync(long actorId, long id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.User(db, actorId, ct);
        return await Project(Visible(db, clock.GetUtcNow().UtcDateTime).AsNoTracking().Where(x => x.EntryId == id))
            .SingleOrDefaultAsync(ct) ?? throw new DomainException(404, "Запись недоступна.");
    }

    public async Task DeleteAsync(long actorId, long id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        var actor = await Access.User(db, actorId, ct);
        var entry = await db.LockEntryAsync(id, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (entry is null || entry.DeletedAt is not null || entry.ExpiresAt <= now) return;
        if (actor.UserId != entry.OwnerId && actor.Role != Roles.Admin)
            throw new DomainException(403, "Можно удалить только свою запись.");
        entry.DeletedAt = now;
        entry.DeletedBy = actorId;
        entry.DeletionReason = (entry.OwnerId == actorId ? DeletionReason.Owner : DeletionReason.Admin).ToString().ToLowerInvariant();
        Access.Event(db, "entry_deleted", now, actorId, id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    internal static IQueryable<Entry> Visible(SkiniRepositories db, DateTime now)
        => db.Entries.Query.Where(x => x.DeletedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now));

    private static IQueryable<EntryDto> Project(IQueryable<Entry> query)
        => query.Select(x => new EntryDto(x.EntryId, x.OwnerId, x.Owner.DisplayName, x.Kind, x.Title, x.Body,
            x.CreatedAt, x.ExpiresAt, x.Attachment == null ? null : x.Attachment.OriginalName,
            x.Attachment == null ? null : x.Attachment.SizeBytes));
}
