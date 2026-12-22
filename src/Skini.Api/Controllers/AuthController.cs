using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Skini.Common;
using Skini.Core;

namespace Skini.Api.Controllers;

[Route("api/auth")]
public sealed class AuthController(AuthProvider auth, UserProvider users) : ActorController
{
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public Task<LoginResponse> Login(LoginRequest request, CancellationToken ct)
        => auth.LoginAsync(request, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local", ct);
    [HttpGet("me")]
    public Task<UserDto> Me(CancellationToken ct) => users.MeAsync(ActorId, ct);
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(bool all = false, CancellationToken ct = default)
    {
        await auth.LogoutAsync(ActorId, long.Parse(User.FindFirstValue("session_id")!), all, ct);
        return NoContent();
    }
    [HttpPost("password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(ActorId, request, ct);
        return NoContent();
    }
}
