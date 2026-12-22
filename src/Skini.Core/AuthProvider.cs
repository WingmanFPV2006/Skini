using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Skini.Common;
using Skini.Data;
using Skini.Data.Repositories;

namespace Skini.Core;

public sealed class LoginAttemptGuard(IMemoryCache cache)
{
    private sealed class Counter { public int Failures; public object Gate { get; } = new(); }
    public void Check(string key)
    {
        if (cache.TryGetValue<Counter>(key, out var value) && value is not null)
            lock (value.Gate)
                if (value.Failures >= 5) throw new DomainException(429, "Слишком много попыток. Повторите через 15 минут.");
    }
    public void Failed(string key)
    {
        var value = cache.GetOrCreate(key, e => { e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15); return new Counter(); })!;
        lock (value.Gate) value.Failures++;
    }
    public void Reset(string key) => cache.Remove(key);
}

public sealed class AuthProvider(SkiniRepositoryFactory factory, IPasswordHasher<AppUser> hasher,
    TimeProvider clock, LoginAttemptGuard attempts)
{
    public async Task<LoginResponse> LoginAsync(LoginRequest request, string clientIp, CancellationToken ct = default)
    {
        var login = request.Login.Trim().ToLowerInvariant();
        if (login.Length > 32 || request.Password.Length > 128 || request.DeviceLabel?.Length > 120)
            throw new DomainException(400, "Недопустимый размер параметров входа.");
        var attemptKey = "login:" + clientIp + ":" + login;
        attempts.Check(attemptKey);
        await using var db = await factory.CreateAsync(ct);
        var user = await db.Users.Query.SingleOrDefaultAsync(x => x.Login == login, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (user is null || !user.IsActive || hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password)
            == PasswordVerificationResult.Failed)
        {
            attempts.Failed(attemptKey);
            Access.Event(db, "login_failure", now);
            await db.SaveChangesAsync(ct);
            throw new DomainException(401, "Неверный логин или пароль.");
        }
        attempts.Reset(attemptKey);
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var expires = now.AddDays(30);
        db.Sessions.Add(new AuthSession { UserId = user.UserId, TokenHash = Hash(token),
            DeviceLabel = request.DeviceLabel, CreatedAt = now, ExpiresAt = expires });
        Access.Event(db, "login_success", now, user.UserId);
        await db.SaveChangesAsync(ct);
        return new LoginResponse(token, expires, Access.Dto(user));
    }

    public async Task<(UserDto User, long SessionId)?> AuthenticateAsync(string token, CancellationToken ct = default)
    {
        if (token.Length is < 40 or > 100) return null;
        var hash = Hash(token);
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await factory.CreateAsync(ct);
        var session = await db.Sessions.Query.AsNoTracking().Include(x => x.User).SingleOrDefaultAsync(x => x.TokenHash == hash
            && x.RevokedAt == null && x.ExpiresAt > now && x.User.IsActive, ct);
        return session is null ? null : (Access.Dto(session.User), session.SessionId);
    }

    public async Task LogoutAsync(long actorId, long sessionId, bool all, CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(ct);
        await Access.User(db, actorId, ct);
        await using var transaction = await db.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Sessions.Query.Where(x => x.UserId == actorId && x.RevokedAt == null && (all || x.SessionId == sessionId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RevokedAt, now), ct);
        Access.Event(db, all ? "sessions_revoked" : "logout", now, actorId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task ChangePasswordAsync(long actorId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        Rules.Password(request.NewPassword);
        await using var db = await factory.CreateAsync(ct);
        var user = await Access.User(db, actorId, ct);
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
            throw new DomainException(400, "Текущий пароль неверен.");
        await using var transaction = await db.BeginTransactionAsync(ct);
        user.PasswordHash = hasher.HashPassword(user, request.NewPassword);
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Sessions.Query.Where(x => x.UserId == actorId && x.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
        Access.Event(db, "password_changed", now, actorId);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
