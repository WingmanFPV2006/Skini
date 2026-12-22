using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Skini.Common;
using Skini.Data;
using Skini.Data.Repositories;

namespace Skini.Core;

public sealed class StorageOptions
{
    public string Root { get; set; } = ".local/uploads";
    public long MaxFileBytes { get; set; } = 104857600;
    public long MaxStorageBytes { get; set; } = 5368709120;
    public long MinFreeBytes { get; set; } = 104857600;
}

public sealed class FileProvider(SkiniRepositoryFactory factory, IOptions<StorageOptions> options,
    TimeProvider clock, EntryProvider entries)
{
    public string Root => Path.GetFullPath(options.Value.Root);
    public string PathFor(Guid key) => Path.Combine(Root, key.ToString("N")[..2], key.ToString("N"));

    public async Task<EntryDto> UploadAsync(long actorId, Stream input, string originalName, string? contentType,
        string title = "", int? lifetimeHours = 24, CancellationToken ct = default)
    {
        if (title.Length > 120) throw new DomainException(400, "Заголовок длиннее 120 символов.");
        var name = Path.GetFileName(originalName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Any(char.IsControl))
            throw new DomainException(400, "Недопустимое имя файла.");
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = Rules.Expiry(lifetimeHours, now);
        var settings = options.Value;
        await using var db = await factory.CreateAsync(ct);
        await Access.User(db, actorId, ct);
        
        if (!await db.TryLockUploadsAsync(ct))
            throw new DomainException(429, "Другая загрузка ещё выполняется. Повторите позже.");
        var key = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(Root, "temp"));
        var temporary = Path.Combine(Root, "temp", key.ToString("N") + ".part");
        try
        {
            var occupied = DiskBytes();
            if (occupied >= settings.MaxStorageBytes) throw new DomainException(507, "Хранилище заполнено.");
            long size = 0;
            byte[] checksum;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[65536];
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;
                    if (size > Math.Min(settings.MaxFileBytes, 104857600))
                        throw new DomainException(413, "Файл превышает допустимый размер.");
                    if (occupied + size > settings.MaxStorageBytes ||
                        new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace < read + settings.MinFreeBytes)
                        throw new DomainException(507, "Недостаточно места в хранилище.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    hash.AppendData(buffer, 0, read);
                }
                await output.FlushAsync(ct);
                output.Flush(flushToDisk: true);
                checksum = hash.GetHashAndReset();
            }
            var destination = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(temporary, destination);
            // A failed/uncertain COMMIT may leave an orphan file. Never delete a possibly committed file here.
            await using var transaction = await db.BeginTransactionAsync(ct);
            var entry = new Entry { OwnerId = actorId, Kind = "file", Title = title, CreatedAt = now, ExpiresAt = expires,
                Attachment = new Attachment { StorageKey = key, OriginalName = name, SizeBytes = size,
                    MediaType = contentType is { Length: > 0 and <= 127 } ? contentType : "application/octet-stream", Sha256 = checksum } };
            db.Entries.Add(entry);
            await db.SaveChangesAsync(ct);
            Access.Event(db, "entry_created", now, actorId, entry.EntryId);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await entries.GetAsync(actorId, entry.EntryId, ct);
        }
        catch (IOException)
        {
            throw new DomainException(507, "Не удалось сохранить файл на диск.");
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { /* Orphan scanner retries later. */ }
            await db.UnlockUploadsAsync();
        }
    }

    public async Task<(Stream Stream, string Name)> DownloadAsync(long actorId, long id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.User(db, actorId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var file = await db.Attachments.Query.AsNoTracking().SingleOrDefaultAsync(x => x.EntryId == id
            && x.Entry.DeletedAt == null && (x.Entry.ExpiresAt == null || x.Entry.ExpiresAt > now), ct)
            ?? throw new DomainException(404, "Файл недоступен.");
        try { return (new FileStream(PathFor(file.StorageKey), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan), file.OriginalName); }
        catch (FileNotFoundException) { throw new DomainException(404, "Файл отсутствует в хранилище."); }
        catch (DirectoryNotFoundException) { throw new DomainException(404, "Файл отсутствует в хранилище."); }
    }

    public long DiskBytes() => Directory.Exists(Root)
        ? Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length) : 0;

    public async Task<StorageDto> UsageAsync(long actorId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.Admin(db, actorId, ct);
        return new StorageDto(await db.Attachments.Query.SumAsync(x => (long?)x.SizeBytes, ct) ?? 0, DiskBytes(),
            options.Value.MaxStorageBytes, await db.Entries.Query.LongCountAsync(x => x.DeletedAt != null, ct));
    }
}
