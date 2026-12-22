using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Skini.Data;

public sealed class SkiniDbContext(DbContextOptions<SkiniDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<AuthSession> Sessions => Set<AuthSession>();
    public DbSet<Entry> Entries => Set<Entry>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AuditEvent> Events => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("skini");
        model.Entity<AppUser>(e =>
        {
            e.ToTable("app_user"); e.HasKey(x => x.UserId);
            e.HasIndex(x => x.Login).IsUnique();
            e.Property(x => x.Login).HasMaxLength(32);
            e.Property(x => x.DisplayName).HasMaxLength(80);
            e.Property(x => x.PasswordHash).HasMaxLength(512);
            e.Property(x => x.Role).HasMaxLength(10);
        });
        model.Entity<AuthSession>(e =>
        {
            e.ToTable("auth_session"); e.HasKey(x => x.SessionId);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.DeviceLabel).HasMaxLength(120);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Entry>(e =>
        {
            e.ToTable("entry"); e.HasKey(x => x.EntryId);
            e.Property(x => x.Kind).HasMaxLength(4);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.DeletionReason).HasMaxLength(7);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.DeletedBy).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Attachment>(e =>
        {
            e.ToTable("attachment"); e.HasKey(x => x.EntryId);
            e.Property(x => x.EntryId).ValueGeneratedNever();
            e.HasIndex(x => x.StorageKey).IsUnique();
            e.Property(x => x.OriginalName).HasMaxLength(255);
            e.Property(x => x.MediaType).HasMaxLength(127);
            e.HasOne(x => x.Entry).WithOne(x => x.Attachment).HasForeignKey<Attachment>(x => x.EntryId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_event"); e.HasKey(x => x.EventId);
            e.Property(x => x.EventCode).HasMaxLength(32);
            e.Property(x => x.Details).HasColumnType("jsonb");
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        });
        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                property.SetColumnName(Regex.Replace(property.Name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant());
    }
}

// Used by Rider/EF design-time tooling; credentials come from the environment.
public sealed class SkiniDesignTimeFactory : IDesignTimeDbContextFactory<SkiniDbContext>
{
    public SkiniDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("SKINI_CONNECTION_STRING")
            ?? throw new InvalidOperationException("Set SKINI_CONNECTION_STRING before using EF tools.");
        return new SkiniDbContext(new DbContextOptionsBuilder<SkiniDbContext>().UseNpgsql(connection).Options);
    }
}
