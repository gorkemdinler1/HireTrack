using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HireTrack;

public sealed class Job
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Department { get; set; } = "";
    public string Location { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsOpen { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Candidate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string CurrentRole { get; set; } = "";
    public string Source { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Application
{
    public int Id { get; set; }
    public int CandidateId { get; set; }
    public int JobId { get; set; }
    public string Stage { get; set; } = "applied";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Interview
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public int Minutes { get; set; }
    public int? InterviewerId { get; set; }
    public string Interviewer { get; set; } = "";
    public string Location { get; set; } = "";
    public string Status { get; set; } = "scheduled";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Activity
{
    public int Id { get; set; }
    public int ApplicationId { get; set; }
    public int? AuthorId { get; set; }
    public int? InterviewId { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class HireDb(DbContextOptions<HireDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<LoginSession> Sessions => Set<LoginSession>();
    public DbSet<RefreshGrant> RefreshGrants => Set<RefreshGrant>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<Candidate> Candidates => Set<Candidate>();
    public DbSet<Application> Applications => Set<Application>();
    public DbSet<Interview> Interviews => Set<Interview>();
    public DbSet<Activity> Activities => Set<Activity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        IdentityModel.Configure(model);
        model.Entity<Candidate>().HasIndex(c => c.Email).IsUnique();
        var applications = model.Entity<Application>();
        applications.HasOne<Job>().WithMany().HasForeignKey(a => a.JobId).OnDelete(DeleteBehavior.Restrict);
        applications.HasOne<Candidate>().WithMany().HasForeignKey(a => a.CandidateId).OnDelete(DeleteBehavior.Restrict);
        applications.HasIndex(a => new { a.JobId, a.CandidateId }).IsUnique();
        applications.ToTable(t => t.HasCheckConstraint("CK_Stage",
            """ "Stage" IN ('applied','screening','interview','offer','hired','rejected') """));

        var interviews = model.Entity<Interview>();
        interviews.HasOne<Application>().WithMany().HasForeignKey(i => i.ApplicationId);
        interviews.HasIndex(i => new { i.Status, i.StartsAt });
        interviews.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Status", """ "Status" IN ('scheduled','completed','cancelled') """);
            t.HasCheckConstraint("CK_Duration", """ "Minutes" BETWEEN 15 AND 180 """);
        });
        model.Entity<Activity>().HasOne<Application>().WithMany().HasForeignKey(e => e.ApplicationId);
        model.Entity<Activity>().HasIndex(e => new { e.ApplicationId, e.CreatedAt });
    }
}

// Keep schema tooling independent of the running web host and its login secret.
public sealed class DesignFactory : IDesignTimeDbContextFactory<HireDb>
{
    public HireDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<HireDb>()
        .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Hire") ?? "Host=localhost;Database=hiretrack")
        .Options);
}
