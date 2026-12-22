using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Skini.Common;
using Skini.Core;
using Xunit;

namespace Skini.Tests;

public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan amount) => _now += amount;
}

public sealed class ApiFixture : IAsyncLifetime
{
    public const string Password = "TestOnly!Password123";
    public string Root { get; } = FindRoot();
    private readonly string _database = "skini_tests_" + Guid.NewGuid().ToString("N");
    private string _adminConnection = "";
    public string Connection { get; private set; } = "";
    public string StorageRoot { get; private set; } = "";
    public TestClock Clock { get; } = new();
    public WebApplicationFactory<Program> App { get; private set; } = null!;
    public HttpClient Admin { get; private set; } = null!;
    public long AdminId { get; private set; }

    public async Task InitializeAsync()
    {
        _adminConnection = Environment.GetEnvironmentVariable("SKINI_TEST_ADMIN_CONNECTION") ?? LocalConnection();
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await new NpgsqlCommand($"CREATE DATABASE \"{_database}\"", admin).ExecuteNonQueryAsync();
        Connection = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _database }.ConnectionString;
        await using (var db = new NpgsqlConnection(Connection))
        {
            await db.OpenAsync();
            await new NpgsqlCommand(await File.ReadAllTextAsync(Path.Combine(Root, "database", "schema.sql")), db).ExecuteNonQueryAsync();
        }
        StorageRoot = Path.Combine(Root, ".local", "test-files", _database);
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Skini"] = Connection, ["Bootstrap:Enabled"] = "false", ["Cleanup:Enabled"] = "false",
                ["Storage:Root"] = StorageRoot, ["Storage:MaxFileBytes"] = "1024", ["Storage:MaxStorageBytes"] = "8192",
                ["Storage:MinFreeBytes"] = "0"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
            });
        });
        using (var scope = App.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<UserProvider>().SeedAdminAsync(new("testadmin", "Test administrator", Password));
        var signedIn = await SignIn("testadmin");
        Admin = signedIn.Client;
        AdminId = signedIn.Response.User.Id;
    }

    public async Task<(HttpClient Client, LoginResponse Response)> SignIn(string login, string password = Password)
    {
        var client = App.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { login, password });
        response.EnsureSuccessStatusCode();
        var signedIn = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signedIn.Token);
        return (client, signedIn);
    }

    public async Task<UserDto> Member(UserRole role = UserRole.Member)
    {
        using var scope = App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserProvider>().CreateAsync(AdminId,
            new("u_" + Guid.NewGuid().ToString("N")[..16], "Test member", Password, role));
    }

    public async Task DisposeAsync()
    {
        Admin?.Dispose();
        if (App is not null) await App.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        if (!_database.StartsWith("skini_tests_", StringComparison.Ordinal) || _database.Length != 44)
            throw new InvalidOperationException("Unsafe test database cleanup target.");
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)", admin).ExecuteNonQueryAsync();
    }

    private string LocalConnection()
    {
        var path = Path.Combine(Root, ".local", "database-secrets.json");
        if (!File.Exists(path)) throw new InvalidOperationException("Run scripts/Setup-Local.ps1 or set SKINI_TEST_ADMIN_CONNECTION.");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = json.RootElement.GetProperty("port").GetInt32(),
            Username = "postgres", Database = "postgres", Password = json.RootElement.GetProperty("postgresPassword").GetString() }.ConnectionString;
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Skini.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Skini.sln was not found.");
    }
}
