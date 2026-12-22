namespace Skini.Data;

public sealed class AppUser
{
    public long UserId { get; set; }
    public string Login { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "member";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class AuthSession
{
    public long SessionId { get; set; }
    public long UserId { get; set; }
    public byte[] TokenHash { get; set; } = [];
    public string? DeviceLabel { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public AppUser User { get; set; } = null!;
}

public sealed class Entry
{
    public long EntryId { get; set; }
    public long OwnerId { get; set; }
    public string Kind { get; set; } = "text";
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public string? DeletionReason { get; set; }
    public long? DeletedBy { get; set; }
    public AppUser Owner { get; set; } = null!;
    public Attachment? Attachment { get; set; }
}

public sealed class Attachment
{
    public long EntryId { get; set; }
    public Guid StorageKey { get; set; }
    public string OriginalName { get; set; } = "";
    public string MediaType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public byte[] Sha256 { get; set; } = [];
    public Entry Entry { get; set; } = null!;
}

public sealed class AuditEvent
{
    public long EventId { get; set; }
    public long? ActorId { get; set; }
    public long? SubjectEntryId { get; set; }
    public string EventCode { get; set; } = "";
    public DateTime OccurredAt { get; set; }
    public string Details { get; set; } = "{}";
}
