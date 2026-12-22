using Microsoft.AspNetCore.Mvc;
using Skini.Common;
using Skini.Core;
using Microsoft.AspNetCore.Authorization;

namespace Skini.Api.Controllers;

[Route("api/users")]
[Authorize(Roles = Roles.Admin)]
public sealed class UsersController(UserProvider users) : ActorController
{
    [HttpGet]
    public Task<IReadOnlyList<UserDto>> List(CancellationToken ct) => users.ListAsync(ActorId, ct);
    [HttpPost]
    public Task<UserDto> Create(CreateUserRequest request, CancellationToken ct) => users.CreateAsync(ActorId, request, ct);
    [HttpPut("{id:long}")]
    public Task<UserDto> Update(long id, UpdateUserRequest request, CancellationToken ct) => users.UpdateAsync(ActorId, id, request, ct);
    [HttpPost("{id:long}/deactivate")]
    public async Task<IActionResult> Deactivate(long id, CancellationToken ct)
    {
        await users.DeactivateAsync(ActorId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:long}/password")]
    public async Task<IActionResult> ResetPassword(long id, ResetPasswordRequest request, CancellationToken ct)
    {
        await users.ResetPasswordAsync(ActorId, id, request.NewPassword, ct);
        return NoContent();
    }
}
