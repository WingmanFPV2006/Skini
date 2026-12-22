using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skini.Data;
using Skini.Data.Repositories;
using Skini.Common;

namespace Skini.Core;

public sealed class CleanupProvider(SkiniRepositoryFactory factory, TimeProvider clock,
    FileProvider files, ILogger<CleanupProvider> logger)
{
    public async Task RunAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await factory.CreateAsync(ct);
        await using (var transaction = await db.BeginTransactionAsync(ct))
        {
            var expired = await db.ExpiredBatchAsync(now, ct);
            foreach (var entry in expired)
            {
                entry.DeletedAt = now; entry.DeletionReason = DeletionReason.Expired.ToString().ToLowerInvariant();
                Access.Event(db, "entry_expired", now, entry: entry.EntryId);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        await using (var transaction = await db.BeginTransactionAsync(ct))
        {
            var deleted = await db.DeletedBatchAsync(ct);
            foreach (var entry in deleted)
            {
                var attachment = await db.Attachments.Query.SingleOrDefaultAsync(x => x.EntryId == entry.EntryId, ct);
                try
                {
                    if (attachment is not null) File.Delete(files.PathFor(attachment.StorageKey));
                    db.Entries.Remove(entry);
                    Access.Event(db, "entry_purged", now, entry: entry.EntryId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Cleanup failed for entry {EntryId}", entry.EntryId);
                    Access.Event(db, "cleanup_failed", now, entry: entry.EntryId);
                }
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        await db.Sessions.Query.Where(x => x.RevokedAt != null || x.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        await db.Events.Query.Where(x => x.OccurredAt < now.AddDays(-30)).ExecuteDeleteAsync(ct);
        await ScanOrphans(db, now, ct);
    }

    private async Task ScanOrphans(SkiniRepositories db, DateTime now, CancellationToken ct)
    {
        
        if (!await db.TryLockUploadsAsync(ct)) return;
        try
        {
            if (!Directory.Exists(files.Root)) return;
            var known = (await db.Attachments.Query.Select(x => x.StorageKey).ToListAsync(ct)).ToHashSet();
            foreach (var path in Directory.EnumerateFiles(files.Root, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(path);
                var temporary = path.EndsWith(".part", StringComparison.Ordinal);
                if (info.LastWriteTimeUtc >= now.AddHours(temporary ? -1 : -24)) continue;
                if (temporary || (Guid.TryParseExact(info.Name, "N", out var key) && !known.Contains(key)))
                    File.Delete(path);
            }
        }
        finally { await db.UnlockUploadsAsync(); }
    }
}
