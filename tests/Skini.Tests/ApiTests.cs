using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skini.Common;
using Skini.Core;
using Skini.Data.Repositories;
using Xunit;

namespace Skini.Tests;

public sealed class ApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Anonymous_and_demo_header_cannot_access_entries()
    {
        using var client = fixture.App.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-UserId", fixture.AdminId.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/entries")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/users", new
        { login = "forged", displayName = "Forged", password = ApiFixture.Password, role = "admin" })).StatusCode);
    }

    [Fact]
    public async Task Member_cannot_delete_another_users_entry_or_promote_self()
    {
        var owner = await fixture.Member();
        var intruder = await fixture.Member();
        using var ownerClient = (await fixture.SignIn(owner.Login)).Client;
        using var intruderClient = (await fixture.SignIn(intruder.Login)).Client;
        var created = await Create(ownerClient, "Owner only deletion");
        Assert.Equal(HttpStatusCode.Forbidden, (await intruderClient.DeleteAsync($"/api/entries/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await intruderClient.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Admin.DeleteAsync($"/api/entries/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.GetAsync($"/api/entries/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Owner_is_taken_from_session_not_request_body()
    {
        var member = await fixture.Member();
        using var client = (await fixture.SignIn(member.Login)).Client;
        var response = await client.PostAsJsonAsync("/api/entries", new
        { kind = "text", body = "Cannot forge owner", ownerId = fixture.AdminId, role = "admin" });
        response.EnsureSuccessStatusCode();
        Assert.Equal(member.Id, (await response.Content.ReadFromJsonAsync<EntryDto>())!.OwnerId);
    }

    [Fact]
    public async Task Logout_revokes_only_current_device_session()
    {
        var member = await fixture.Member();
        using var first = (await fixture.SignIn(member.Login)).Client;
        using var second = (await fixture.SignIn(member.Login)).Client;
        (await first.PostAsync("/api/auth/logout", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/auth/me")).StatusCode);
        (await second.PostAsync("/api/auth/logout?all=true", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Password_change_revokes_sessions_and_rejects_old_password()
    {
        var member = await fixture.Member();
        using var client = (await fixture.SignIn(member.Login)).Client;
        const string changed = "ChangedTest!Password123";
        (await client.PostAsJsonAsync("/api/auth/password", new
        { currentPassword = ApiFixture.Password, newPassword = changed })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
        using var anonymous = fixture.App.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/auth/login",
            new { login = member.Login, password = ApiFixture.Password })).StatusCode);
        using var refreshed = (await fixture.SignIn(member.Login, changed)).Client;
        Assert.Equal(HttpStatusCode.OK, (await refreshed.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Deactivation_blocks_existing_session()
    {
        var member = await fixture.Member();
        using var client = (await fixture.SignIn(member.Login)).Client;
        (await fixture.Admin.PostAsync($"/api/users/{member.Id}/deactivate", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Password_and_session_secrets_are_not_stored_as_plaintext()
    {
        var member = await fixture.Member();
        var signedIn = await fixture.SignIn(member.Login);
        using var client = signedIn.Client;
        using var scope = fixture.App.Services.CreateScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<SkiniRepositoryFactory>().CreateAsync();
        var user = await db.Users.Query.SingleAsync(x => x.UserId == member.Id);
        Assert.NotEqual(ApiFixture.Password, user.PasswordHash);
        var session = await db.Sessions.Query.SingleAsync(x => x.UserId == member.Id);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(signedIn.Response.Token)), session.TokenHash);
        Assert.Equal(32, session.TokenHash.Length);
    }

    [Fact]
    public async Task Expiration_hides_entry_before_cleanup_and_then_removes_it()
    {
        var entry = await Create(fixture.Admin, "Expires in an hour", lifetimeHours: 1);
        fixture.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Admin.GetAsync($"/api/entries/{entry.Id}")).StatusCode);
        using var scope = fixture.App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CleanupProvider>().RunAsync();
        await using var db = await scope.ServiceProvider.GetRequiredService<SkiniRepositoryFactory>().CreateAsync();
        Assert.False(await db.Entries.Query.AnyAsync(x => x.EntryId == entry.Id));
    }

    [Fact]
    public async Task Pagination_handles_identical_creation_times_and_literal_search()
    {
        var member = await fixture.Member();
        using var client = (await fixture.SignIn(member.Login)).Client;
        for (var i = 0; i < 25; i++) await Create(client, $"Row {i} literal_%");
        var page = (await client.GetFromJsonAsync<EntryPage>("/api/entries?mine=true&search=literal_%25"))!;
        Assert.Equal(20, page.Items.Count);
        var cursor = Uri.EscapeDataString(page.NextTime!.Value.ToString("O"));
        var second = (await client.GetFromJsonAsync<EntryPage>($"/api/entries?mine=true&search=literal_%25&beforeTime={cursor}&beforeId={page.NextId}"))!;
        Assert.Equal(5, second.Items.Count);
        Assert.Equal(25, page.Items.Concat(second.Items).Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public async Task File_round_trip_boundary_and_deletion_work()
    {
        var bytes = Enumerable.Range(0, 1024).Select(x => (byte)(x % 251)).ToArray();
        using var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "test.bin" } };
        var uploaded = await fixture.Admin.PostAsync("/api/entries/files", form);
        uploaded.EnsureSuccessStatusCode();
        var entry = (await uploaded.Content.ReadFromJsonAsync<EntryDto>())!;
        Assert.Equal(bytes, await fixture.Admin.GetByteArrayAsync($"/api/entries/{entry.Id}/file"));
        using var tooLarge = new MultipartFormDataContent { { new ByteArrayContent(new byte[1025]), "file", "too-large.bin" } };
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await fixture.Admin.PostAsync("/api/entries/files", tooLarge)).StatusCode);
        (await fixture.Admin.DeleteAsync($"/api/entries/{entry.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Admin.GetAsync($"/api/entries/{entry.Id}/file")).StatusCode);
        using var scope = fixture.App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CleanupProvider>().RunAsync();
        await using var db = await scope.ServiceProvider.GetRequiredService<SkiniRepositoryFactory>().CreateAsync();
        Assert.False(await db.Attachments.Query.AnyAsync(x => x.EntryId == entry.Id));
    }

    [Fact]
    public async Task Login_is_limited_after_repeated_failures()
    {
        using var client = fixture.App.CreateClient();
        var unknown = "unknown_" + Guid.NewGuid().ToString("N")[..10];
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/login",
                new { login = unknown, password = "wrong" })).StatusCode);
        Assert.Equal((HttpStatusCode)429, (await client.PostAsJsonAsync("/api/auth/login",
            new { login = unknown, password = "wrong" })).StatusCode);
    }

    [Fact]
    public async Task Concurrent_demotions_cannot_remove_last_administrator()
    {
        var another = await fixture.Member(UserRole.Admin);
        using var scope = fixture.App.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserProvider>();
        async Task<bool> Demote(long id)
        {
            try { await users.UpdateAsync(id, id, new("Demoted", UserRole.Member)); return true; }
            catch (DomainException ex) when (ex.StatusCode == 409) { return false; }
        }
        try
        {
            var outcomes = await Task.WhenAll(Demote(fixture.AdminId), Demote(another.Id));
            Assert.Single(outcomes, x => x);
            await using var db = await scope.ServiceProvider.GetRequiredService<SkiniRepositoryFactory>().CreateAsync();
            Assert.Equal(1, await db.Users.Query.CountAsync(x => x.Role == Roles.Admin && x.IsActive));
        }
        finally
        {
            await using var db = await scope.ServiceProvider.GetRequiredService<SkiniRepositoryFactory>().CreateAsync();
            await db.Users.Query.Where(x => x.UserId == fixture.AdminId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, Roles.Admin));
            await db.Users.Query.Where(x => x.UserId == another.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Role, Roles.Member));
        }
    }

    [Fact]
    public async Task Swagger_exposes_bearer_authentication()
    {
        using var client = fixture.App.CreateClient();
        var json = await client.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("bearer", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/api/auth/login", json);
        Assert.DoesNotContain("X-Demo-UserId", json);
    }

    private static async Task<EntryDto> Create(HttpClient client, string body, int? lifetimeHours = 24)
    {
        var response = await client.PostAsJsonAsync("/api/entries", new { kind = "text", body, lifetimeHours });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<EntryDto>())!;
    }
}
