using Microsoft.EntityFrameworkCore;
using Skini.Common;
using Skini.Data;
using Skini.Data.Repositories;

namespace Skini.Core;

internal static class Access
{
    public static async Task<AppUser> User(SkiniRepositories db, long id, CancellationToken ct)
        => await db.Users.Query.SingleOrDefaultAsync(x => x.UserId == id && x.IsActive, ct)
           ?? throw new DomainException(401, "Требуется действующая сессия.");

    public static async Task<AppUser> Admin(SkiniRepositories db, long id, CancellationToken ct)
    {
        var actor = await User(db, id, ct);
        if (actor.Role != Roles.Admin) throw new DomainException(403, "Нужна роль администратора.");
        return actor;
    }

    public static void Event(SkiniRepositories db, string code, DateTime now, long? actor = null, long? entry = null)
        => db.Events.Add(new AuditEvent { EventCode = code, ActorId = actor, SubjectEntryId = entry, OccurredAt = now });

    public static UserDto Dto(AppUser user) => new(user.UserId, user.Login, user.DisplayName, user.Role, user.IsActive);
}
