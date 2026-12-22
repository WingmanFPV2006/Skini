using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Skini.Common;
using Skini.Data;
using Skini.Data.Repositories;

namespace Skini.Core;

public sealed class UserProvider(SkiniRepositoryFactory factory, IPasswordHasher<AppUser> hasher, TimeProvider clock)
{
    public async Task<bool> SeedAdminAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        var user = MakeUser(request with { Role = UserRole.Admin });
        await using var db = await factory.CreateAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await LockAdmins(db, ct);
        if (await db.Users.Query.AnyAsync(ct)) return false;
        db.Users.Add(user);
        Access.Event(db, "user_created", clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<UserDto> CreateAsync(long actorId, CreateUserRequest request, CancellationToken ct = default)
    {
        var user = MakeUser(request);
        await using var db = await factory.CreateAsync(ct);
        await Access.Admin(db, actorId, ct);
        db.Users.Add(user);
        Access.Event(db, "user_created", clock.GetUtcNow().UtcDateTime, actorId);
        await db.SaveChangesAsync(ct);
        return Access.Dto(user);
    }

    public async Task<IReadOnlyList<UserDto>> ListAsync(long actorId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.Admin(db, actorId, ct);
        return await db.Users.Query.AsNoTracking().OrderBy(x => x.UserId)
            .Select(x => new UserDto(x.UserId, x.Login, x.DisplayName, x.Role, x.IsActive)).ToListAsync(ct);
    }

    public async Task<UserDto> UpdateAsync(long actorId, long targetId, UpdateUserRequest request, CancellationToken ct = default)
    {
        var name = Rules.Name(request.DisplayName);
        Rules.Role(request.Role);
        await using var db = await factory.CreateAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await LockAdmins(db, ct);
        await Access.Admin(db, actorId, ct);
        var target = await db.Users.Query.SingleOrDefaultAsync(x => x.UserId == targetId, ct)
            ?? throw new DomainException(404, "Пользователь не найден.");
        if (target.Role == Roles.Admin && target.IsActive && request.Role != UserRole.Admin)
            await EnsureOtherAdmin(db, targetId, ct);
        target.DisplayName = name;
        target.Role = request.Role.ToString().ToLowerInvariant();
        Access.Event(db, "user_changed", clock.GetUtcNow().UtcDateTime, actorId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Access.Dto(target);
    }

    public async Task DeactivateAsync(long actorId, long targetId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        await LockAdmins(db, ct);
        await Access.Admin(db, actorId, ct);
        var target = await db.Users.Query.SingleOrDefaultAsync(x => x.UserId == targetId, ct)
            ?? throw new DomainException(404, "Пользователь не найден.");
        if (!target.IsActive) return;
        if (target.Role == Roles.Admin) await EnsureOtherAdmin(db, targetId, ct);
        target.IsActive = false;
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Sessions.Query.Where(x => x.UserId == targetId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        Access.Event(db, "user_deactivated", now, actorId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ResetPasswordAsync(long actorId, long targetId, string password, CancellationToken ct = default)
    {
        Rules.Password(password);
        await using var db = await factory.CreateAsync(ct);
        await Access.Admin(db, actorId, ct);
        var target = await db.Users.Query.SingleOrDefaultAsync(x => x.UserId == targetId, ct)
            ?? throw new DomainException(404, "Пользователь не найден.");
        await using var transaction = await db.BeginTransactionAsync(ct);
        target.PasswordHash = hasher.HashPassword(target, password);
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Sessions.Query.Where(x => x.UserId == targetId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        Access.Event(db, "password_changed", now, actorId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private AppUser MakeUser(CreateUserRequest request)
    {
        Rules.Password(request.Password);
        Rules.Role(request.Role);
        var user = new AppUser { Login = Rules.Login(request.Login), DisplayName = Rules.Name(request.DisplayName),
            Role = request.Role.ToString().ToLowerInvariant(), CreatedAt = clock.GetUtcNow().UtcDateTime };
        user.PasswordHash = hasher.HashPassword(user, request.Password);
        return user;
    }

    private static Task LockAdmins(SkiniRepositories db, CancellationToken ct)
        => db.LockAdminsAsync(ct);

    public async Task<UserDto> MeAsync(long actorId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        return Access.Dto(await Access.User(db, actorId, ct));
    }

    private static async Task EnsureOtherAdmin(SkiniRepositories db, long targetId, CancellationToken ct)
    {
        if (!await db.Users.Query.AnyAsync(x => x.UserId != targetId && x.Role == Roles.Admin && x.IsActive, ct))
            throw new DomainException(409, "Нельзя отключить или понизить роль последнего активного администратора.");
    }
}
