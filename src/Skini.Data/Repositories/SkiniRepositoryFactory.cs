using System.Collections;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Skini.Data.Repositories;

// Repositories own persistence; the Core library owns business decisions.
public class Repository<T>(DbSet<T> set) : IQueryable<T>, IAsyncEnumerable<T> where T : class
{
    public Type ElementType => ((IQueryable<T>)set).ElementType;
    public Expression Expression => ((IQueryable<T>)set).Expression;
    public IQueryProvider Provider => ((IQueryable<T>)set).Provider;
    public IEnumerator<T> GetEnumerator() => ((IQueryable<T>)set).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken ct = default)
        => set.AsAsyncEnumerable().GetAsyncEnumerator(ct);
    public void Add(T entity) => set.Add(entity);
    public void Remove(T entity) => set.Remove(entity);
}

public sealed class SkiniRepositoryFactory(IDbContextFactory<SkiniDbContext> factory)
{
    public async Task<SkiniRepositories> CreateAsync(CancellationToken ct = default)
        => new(await factory.CreateDbContextAsync(ct));
}

// One operation gets one context and a shared transaction across its repositories.
public sealed class SkiniRepositories(SkiniDbContext context) : IAsyncDisposable
{
    public Repository<AppUser> Users { get; } = new(context.Users);
    public Repository<AuthSession> Sessions { get; } = new(context.Sessions);
    public Repository<Entry> Entries { get; } = new(context.Entries);
    public Repository<Attachment> Attachments { get; } = new(context.Attachments);
    public Repository<AuditEvent> Events { get; } = new(context.Events);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => context.SaveChangesAsync(ct);
    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken ct = default)
        => context.Database.BeginTransactionAsync(ct);
    public Task LockAdminsAsync(CancellationToken ct = default)
        => context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(73031,2)", ct);

    public async Task<bool> TryLockUploadsAsync(CancellationToken ct = default)
    {
        await context.Database.OpenConnectionAsync(ct);
        return await context.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(73031,1) AS \"Value\"").SingleAsync(ct);
    }
    public Task UnlockUploadsAsync()
        => context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(73031,1)", CancellationToken.None);

    public Task<Entry?> LockEntryAsync(long id, CancellationToken ct = default)
        => context.Entries.FromSqlInterpolated($"SELECT * FROM skini.entry WHERE entry_id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
    public Task<List<Entry>> ExpiredBatchAsync(DateTime now, CancellationToken ct = default)
        => context.Entries.FromSqlInterpolated($"SELECT * FROM skini.entry WHERE deleted_at IS NULL AND expires_at <= {now} ORDER BY expires_at,entry_id LIMIT 50 FOR UPDATE SKIP LOCKED").ToListAsync(ct);
    public Task<List<Entry>> DeletedBatchAsync(CancellationToken ct = default)
        => context.Entries.FromSqlRaw("SELECT * FROM skini.entry WHERE deleted_at IS NOT NULL ORDER BY deleted_at,entry_id LIMIT 50 FOR UPDATE SKIP LOCKED").ToListAsync(ct);
    public ValueTask DisposeAsync() => context.DisposeAsync();
}
