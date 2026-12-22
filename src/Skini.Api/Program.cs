using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Text.Json.Serialization;
using Npgsql;
using Skini.Common;
using Skini.Core;
using Skini.Data;
using Skini.Data.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi;
using System.Threading.RateLimiting;
using Skini.Api;
using Skini.Api.Security;

var builder = WebApplication.CreateBuilder(args);
var directory = new DirectoryInfo(builder.Environment.ContentRootPath);
while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
    directory = directory.Parent;
var repositoryRoot = directory?.FullName ?? builder.Environment.ContentRootPath;
if (!builder.Environment.IsEnvironment("Testing"))
    builder.Configuration.AddJsonFile(Path.Combine(repositoryRoot, ".local", "appsettings.Local.json"), optional: true)
        .AddEnvironmentVariables();
builder.Services.AddDbContextFactory<SkiniDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Skini")));
builder.Services.AddScoped<SkiniRepositoryFactory>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddScoped<UserProvider>();
builder.Services.AddScoped<EntryProvider>();
builder.Services.AddScoped<FileProvider>();
builder.Services.AddScoped<CleanupProvider>();
builder.Services.AddScoped<AuditProvider>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<LoginAttemptGuard>();
builder.Services.AddScoped<AuthProvider>();
builder.Services.AddAuthentication("Bearer").AddScheme<AuthenticationSchemeOptions, BearerHandler>("Bearer", _ => { });
builder.Services.AddAuthorization();
if (builder.Configuration.GetValue("Cleanup:Enabled", true)) builder.Services.AddHostedService<CleanupWorker>();
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.PostConfigure<StorageOptions>(o => o.Root = Path.GetFullPath(o.Root, repositoryRoot));
builder.Services.AddControllers().AddJsonOptions(o =>
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase, false)));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "Скинь — локальный API", Version = "v1",
        Description = "Выполните POST /api/auth/login и вставьте Token в Authorize. Учётные данные находятся только в .local/demo-accounts.txt." });
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer",
        Description = "Токен сессии из ответа login. Это непрозрачный Bearer-токен, не JWT." });
    o.AddSecurityRequirement(document => new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddConcurrencyLimiter("uploads", limiter => { limiter.PermitLimit = 1; limiter.QueueLimit = 0; });
    o.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 30, Window = TimeSpan.FromMinutes(15), QueueLimit = 0, AutoReplenishment = true }));
});
var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        var (status, message) = ex switch
        {
            DomainException domain => (domain.StatusCode, domain.Message),
            DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } => (409, "Такая запись уже существует."),
            DbUpdateException { InnerException: PostgresException { SqlState: "23514" or "22001" } } => (400, "Данные нарушают ограничения базы."),
            NpgsqlException or DbUpdateException => (503, "База данных временно недоступна."),
            _ => (500, "Внутренняя ошибка сервера.")
        };
        if (status >= 500) app.Logger.LogError(ex, "Request failed: {Path}", context.Request.Path);
        context.Response.StatusCode = status;
        if (status == 429) context.Response.Headers.RetryAfter = "60";
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = message });
    }
});
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (IDbContextFactory<SkiniDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    return await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready", application = "Skini" })
        : Results.StatusCode(503);
});
app.MapControllers();
if (builder.Configuration.GetValue<bool>("Bootstrap:Enabled"))
{
    using var scope = app.Services.CreateScope();
    var config = builder.Configuration.GetSection("Bootstrap");
    await scope.ServiceProvider.GetRequiredService<UserProvider>().SeedAdminAsync(new CreateUserRequest(
        config["Login"] ?? "admin", config["DisplayName"] ?? "Administrator",
        config["Password"] ?? throw new InvalidOperationException("Bootstrap password is required."), UserRole.Admin));
}
app.Run();
public partial class Program;
