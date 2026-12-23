using Fenrarr.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Fenrarr.Infrastructure.Data;

public sealed class FenrarrDbContext(DbContextOptions<FenrarrDbContext> options) : DbContext(options)
{
    public DbSet<WatchedFolder> Folders => Set<WatchedFolder>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<JobVolume> JobVolumes => Set<JobVolume>();

    public DbSet<JobEvent> JobEvents => Set<JobEvent>();

    public DbSet<Placement> Placements => Set<Placement>();

    public DbSet<ProducedArchive> ProducedArchives => Set<ProducedArchive>();

    public DbSet<ServiceSettings> Settings => Set<ServiceSettings>();

    public DbSet<AdminAccount> Admin => Set<AdminAccount>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite does not keep the kind. Every stored time is UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<JobState>().HaveConversion<string>();
        configurationBuilder.Properties<CancelReason>().HaveConversion<string>();
        configurationBuilder.Properties<JobEventLevel>().HaveConversion<string>();
        configurationBuilder.Properties<ExtractionStatus>().HaveConversion<string>();
        configurationBuilder.Properties<ArchiveFormat>().HaveConversion<string>();
        configurationBuilder.Properties<OutputLocation>().HaveConversion<string>();
        configurationBuilder.Properties<PostAction>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WatchedFolder>(folder =>
        {
            folder.HasIndex(f => f.Path).IsUnique();
            folder.HasMany(f => f.ProtectedPasswords).WithOne().HasForeignKey(p => p.FolderId);
        });
        modelBuilder.Entity<FolderPassword>().ToTable("FolderPasswords");

        modelBuilder.Entity<Job>(job =>
        {
            job.HasOne(j => j.Folder).WithMany().HasForeignKey(j => j.FolderId).OnDelete(DeleteBehavior.SetNull);
            job.HasMany(j => j.Volumes).WithOne().HasForeignKey(v => v.JobId);
            job.HasMany(j => j.Events).WithOne().HasForeignKey(e => e.JobId);
            job.HasMany(j => j.Placements).WithOne().HasForeignKey(p => p.JobId);
            job.HasIndex(j => j.State);
        });

        modelBuilder.Entity<ProducedArchive>(produced =>
        {
            produced.HasOne<Job>().WithMany().HasForeignKey(p => p.JobId);
            produced.HasIndex(p => p.Path);
        });

        modelBuilder.Entity<AdminAccount>().Property(a => a.Id).ValueGeneratedNever();
        modelBuilder.Entity<ServiceSettings>().Property(s => s.Id).ValueGeneratedNever();
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}

/// <summary>Used only by "dotnet ef".</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FenrarrDbContext>
{
    public FenrarrDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FenrarrDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
