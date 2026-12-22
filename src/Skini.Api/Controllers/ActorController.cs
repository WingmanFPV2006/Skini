using Microsoft.AspNetCore.Mvc;
using Skini.Common;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace Skini.Api.Controllers;

[ApiController]
[Authorize]
public abstract class ActorController : ControllerBase
{
    protected long ActorId => long.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0
        ? id : throw new DomainException(401, "Требуется вход.");
}
