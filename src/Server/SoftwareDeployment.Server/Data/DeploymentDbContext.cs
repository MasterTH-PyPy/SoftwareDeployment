using Microsoft.EntityFrameworkCore;

namespace SoftwareDeployment.Server.Data;

public sealed class DeploymentDbContext(DbContextOptions<DeploymentDbContext> options)
    : DbContext(options)
{
    public DbSet<ClientEntity> Clients => Set<ClientEntity>();
    public DbSet<PackageEntity> Packages => Set<PackageEntity>();
    public DbSet<PackageVersionEntity> PackageVersions => Set<PackageVersionEntity>();
    public DbSet<AssignmentEntity> Assignments => Set<AssignmentEntity>();
    public DbSet<ClientPackageStateEntity> ClientPackageStates => Set<ClientPackageStateEntity>();
    public DbSet<InstallLogEntity> InstallLogs => Set<InstallLogEntity>();
    public DbSet<AuditLogEntity> AuditLogs => Set<AuditLogEntity>();
    public DbSet<AppUserEntity> Users => Set<AppUserEntity>();
    public DbSet<ClientGroupEntity> ClientGroups => Set<ClientGroupEntity>();
    public DbSet<ClientGroupMemberEntity> ClientGroupMembers => Set<ClientGroupMemberEntity>();
    public DbSet<UserGroupEntity> UserGroups => Set<UserGroupEntity>();
    public DbSet<ClientSidEntity> ClientSids => Set<ClientSidEntity>();
    public DbSet<SettingsEntity> Settings => Set<SettingsEntity>();
    public DbSet<PackageStepEntity> PackageSteps => Set<PackageStepEntity>();
    public DbSet<AgentPushJobEntity> AgentPushJobs => Set<AgentPushJobEntity>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ClientEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.MachineName, x.Domain });
            e.Property(x => x.MachineName).HasMaxLength(256);
            e.Property(x => x.Domain).HasMaxLength(256);
        });

        b.Entity<PackageEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(256).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<PackageVersionEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Package)
                .WithMany(p => p.Versions)
                .HasForeignKey(x => x.PackageId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PackageId, x.Version }).IsUnique();
            e.Property(x => x.Version).HasMaxLength(128).IsRequired();
        });

        b.Entity<AssignmentEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Package)
                .WithMany(p => p.Assignments)
                .HasForeignKey(x => x.PackageId)
                .OnDelete(DeleteBehavior.Cascade);
            // A principal cannot be assigned the same package twice.
            e.HasIndex(x => new { x.PackageId, x.TargetSid }).IsUnique();
            e.Property(x => x.TargetSid).HasMaxLength(256);
        });

        b.Entity<ClientPackageStateEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Client)
                .WithMany(c => c.PackageStates)
                .HasForeignKey(x => x.ClientId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ClientId, x.PackageId }).IsUnique();
        });

        b.Entity<InstallLogEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Client)
                .WithMany(c => c.Logs)
                .HasForeignKey(x => x.ClientId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ReportedAtUtc);
        });

        b.Entity<AuditLogEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TimestampUtc);
            e.Property(x => x.Actor).HasMaxLength(128);
            e.Property(x => x.Action).HasMaxLength(128);
        });

        b.Entity<AppUserEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(128).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(256);
        });

        b.Entity<ClientGroupEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        });

        b.Entity<ClientGroupMemberEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.GroupId);
            e.Property(x => x.TargetSid).HasMaxLength(256);
            e.Property(x => x.TargetName).HasMaxLength(256);
        });

        b.Entity<UserGroupEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.GroupId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.GroupId);
        });

        b.Entity<ClientSidEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ClientId);
            e.HasIndex(x => x.Sid);
            e.Property(x => x.Sid).HasMaxLength(256);
        });

        b.Entity<SettingsEntity>(e =>
        {
            e.HasKey(x => x.Id);
            // Single fixed row (Id = 1); do not treat as auto-increment.
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        b.Entity<PackageStepEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.PackageVersion)
                .WithMany(v => v.Steps)
                .HasForeignKey(x => x.PackageVersionId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PackageVersionId, x.StepOrder }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.CommandFileName).HasMaxLength(512);
            e.Property(x => x.SuccessExitCodes).HasMaxLength(128);
            e.Property(x => x.CompletionCheckSuccessExitCodes).HasMaxLength(128);
            e.Property(x => x.PayloadFileName).HasMaxLength(256);
            e.Property(x => x.PayloadStoredName).HasMaxLength(64);
            e.Property(x => x.PayloadSha256).HasMaxLength(64);
        });

        b.Entity<AgentPushJobEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CreatedUtc);
            e.Property(x => x.TargetHost).HasMaxLength(256).IsRequired();
            e.Property(x => x.RequestedBy).HasMaxLength(128);
        });
    }
}
