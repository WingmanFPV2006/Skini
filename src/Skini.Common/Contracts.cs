namespace Skini.Common;

public static class Roles
{
    public const string Admin = "admin";
    public const string Member = "member";
}

public record CreateEntryRequest(EntryKind Kind, string? Body, string Title = "", int? LifetimeHours = 24);
public record EntryDto(long Id, long OwnerId, string Author, string Kind, string Title, string? Body,
    DateTime CreatedAt, DateTime? ExpiresAt, string? FileName, long? FileSize);
public record EntryPage(IReadOnlyList<EntryDto> Items, DateTime? NextTime, long? NextId);
public record UserDto(long Id, string Login, string DisplayName, string Role, bool IsActive);
public record CreateUserRequest(string Login, string DisplayName, string Password, UserRole Role = UserRole.Member);
public record UpdateUserRequest(string DisplayName, UserRole Role);
public record LoginRequest(string Login, string Password, string? DeviceLabel = null);
public record LoginResponse(string Token, DateTime ExpiresAt, UserDto User);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record ResetPasswordRequest(string NewPassword);
public record StorageDto(long TrackedBytes, long DiskBytes, long LimitBytes, long PendingDeletion);
public record AuditDto(long Id, long? ActorId, long? EntryId, string Code, DateTime OccurredAt);

public sealed class DomainException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
