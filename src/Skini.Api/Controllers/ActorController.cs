using Microsoft.AspNetCore.Mvc;
using Skini.Common;

namespace Skini.Api.Controllers;

[ApiController]
public abstract class ActorController : ControllerBase
{
    // Lab 3 uses an explicit demo identity. Lab 4 replaces it with authenticated claims.
    protected long ActorId => long.TryParse(Request.Headers["X-Demo-UserId"], out var id) && id > 0
        ? id : throw new DomainException(400, "Для демонстрации №3 задайте X-Demo-UserId.");
}
