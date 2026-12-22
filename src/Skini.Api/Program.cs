using Microsoft.EntityFrameworkCore;
using Skini.Data;

var builder = WebApplication.CreateBuilder(args);
var directory = new DirectoryInfo(builder.Environment.ContentRootPath);
while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
    directory = directory.Parent;
var repositoryRoot = directory?.FullName ?? builder.Environment.ContentRootPath;
builder.Configuration.AddJsonFile(Path.Combine(repositoryRoot, ".local", "appsettings.Local.json"), optional: true)
    .AddEnvironmentVariables();
builder.Services.AddDbContextFactory<SkiniDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Skini")));
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.MapGet("/health", () => Results.Ok(new { status = "ready", application = "Skini" }));
app.MapControllers();
app.Run();
public partial class Program;
