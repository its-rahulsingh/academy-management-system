using System.Text.Json;
using System.Text.RegularExpressions;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Academy.Api.Data;

/// <summary>
/// Single database, shared schema, one <c>tenant_id</c> column per academy-owned table.
/// Isolation is enforced here rather than in each endpoint:
/// reads go through a global query filter, writes through <see cref="ApplyTenantRules"/>.
/// </summary>
public sealed partial class AcademyDbContext(DbContextOptions<AcademyDbContext> options, ICurrentUser currentUser)
    : DbContext(options)
{
    /// <summary>Evaluated per query; null means "no academy" and therefore matches no tenant-owned row.</summary>
    public Guid? CurrentTenantId => currentUser.TenantId;

    // Platform
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionInvoice> SubscriptionInvoices => Set<SubscriptionInvoice>();
    public DbSet<TenantLogo> TenantLogos => Set<TenantLogo>();

    // Identity
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<Infrastructure.Auth.SignInKey> SignInKeys => Set<Infrastructure.Auth.SignInKey>();

    // Academy
    public DbSet<AcademicYear> AcademicYears => Set<AcademicYear>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<CourseSubject> CourseSubjects => Set<CourseSubject>();
    public DbSet<FacultySubject> FacultySubjects => Set<FacultySubject>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Faculty> Faculty => Set<Faculty>();
    public DbSet<StudentPayment> StudentPayments => Set<StudentPayment>();
    public DbSet<FeeAdjustment> FeeAdjustments => Set<FeeAdjustment>();
    public DbSet<FacultyPayout> FacultyPayouts => Set<FacultyPayout>();
    public DbSet<FacultySession> FacultySessions => Set<FacultySession>();
    public DbSet<FacultyClock> FacultyClocks => Set<FacultyClock>();
    public DbSet<AdmissionApplication> AdmissionApplications => Set<AdmissionApplication>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseProof> ExpenseProofs => Set<ExpenseProof>();
    public DbSet<TeachingDeck> TeachingDecks => Set<TeachingDeck>();
    public DbSet<TeachingDeckCourse> TeachingDeckCourses => Set<TeachingDeckCourse>();
    public DbSet<TeachingSession> TeachingSessions => Set<TeachingSession>();
    public DbSet<Lecture> Lectures => Set<Lecture>();
    public DbSet<LectureCourse> LectureCourses => Set<LectureCourse>();
    public DbSet<LectureAttendance> LectureAttendances => Set<LectureAttendance>();
    public DbSet<TimetableSlot> TimetableSlots => Set<TimetableSlot>();
    public DbSet<SyllabusChapter> SyllabusChapters => Set<SyllabusChapter>();
    public DbSet<LectureChapter> LectureChapters => Set<LectureChapter>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<StudentLeave> StudentLeaves => Set<StudentLeave>();
    public DbSet<TeachingSessionInk> TeachingSessionInks => Set<TeachingSessionInk>();
    public DbSet<AiCreditEntry> AiCreditEntries => Set<AiCreditEntry>();
    public DbSet<AiCreditAccount> AiCreditAccounts => Set<AiCreditAccount>();
    public DbSet<AcademyTest> Tests => Set<AcademyTest>();
    public DbSet<TestResult> TestResults => Set<TestResult>();
    public DbSet<TenantCounter> TenantCounters => Set<TenantCounter>();

    // Operations
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AuditFlagReview> AuditFlagReviews => Set<AuditFlagReview>();

    // Owner analytics: hourly usage counts (no personal data) and owner settings
    public DbSet<Infrastructure.Usage.UsageHour> UsageHours => Set<Infrastructure.Usage.UsageHour>();
    public DbSet<Infrastructure.Usage.UsageUserHour> UsageUserHours => Set<Infrastructure.Usage.UsageUserHour>();
    public DbSet<Infrastructure.Usage.UsagePeakHour> UsagePeakHours => Set<Infrastructure.Usage.UsagePeakHour>();
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();
    public DbSet<Infrastructure.Usage.DatabaseSizeDay> DatabaseSizeDays => Set<Infrastructure.Usage.DatabaseSizeDay>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();
    public DbSet<Batch> Batches => Set<Batch>();

    // Notifications: the bell, phones to push to, and notices the office sent
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<Notice> Notices => Set<Notice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasSequence<long>(InvoiceNumberSequence);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AcademyDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)).ToList())
        {
            GetType().GetMethod(nameof(ConfigureTenantOwned), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .MakeGenericMethod(entityType.ClrType)
                .Invoke(this, [modelBuilder]);
        }

        // Users and audit rows have a nullable tenant: owners (null) see platform rows, academies see only their own.
        modelBuilder.Entity<AppUser>().HasQueryFilter(u => u.TenantId == CurrentTenantId);
        modelBuilder.Entity<AuditLog>().HasQueryFilter(a => a.TenantId == CurrentTenantId);
        modelBuilder.Entity<PasswordResetToken>().HasQueryFilter(t => t.User.TenantId == CurrentTenantId);

        ApplySnakeCaseNames(modelBuilder);
    }

    public const string InvoiceNumberSequence = "subscription_invoice_number_seq";

    private void ConfigureTenantOwned<T>(ModelBuilder modelBuilder) where T : class, ITenantOwned
    {
        modelBuilder.Entity<T>().HasQueryFilter(e => e.TenantId == CurrentTenantId);
        modelBuilder.Entity<T>().HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>PostgreSQL folds unquoted identifiers to lower case, so snake_case keeps hand-written SQL free of quoting.</summary>
    private static void ApplySnakeCaseNames(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties()) property.SetColumnName(ToSnakeCase(property.GetColumnName()));
            foreach (var key in entity.GetKeys()) key.SetName(ToSnakeCase(key.GetName()!));
            foreach (var foreignKey in entity.GetForeignKeys()) foreignKey.SetConstraintName(ToSnakeCase(foreignKey.GetConstraintName()!));
            foreach (var index in entity.GetIndexes()) index.SetDatabaseName(ToSnakeCase(index.GetDatabaseName()!));
        }
    }

    internal static string ToSnakeCase(string name) => SnakeBoundary().Replace(name, "$1_$2").ToLowerInvariant();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex SnakeBoundary();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyTenantRules();
        AddAuditEntries();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyTenantRules();
        AddAuditEntries();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Stamps new rows with the caller's academy and refuses any write that crosses academies.
    /// A bug in an endpoint therefore fails loudly instead of leaking or corrupting another academy's data.
    /// </summary>
    private void ApplyTenantRules()
    {
        var tenantId = currentUser.TenantId;
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty)
            {
                entry.Entity.TenantId = tenantId
                    ?? throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} was saved without a tenant.");
            }

            if (tenantId is not null && entry.Entity.TenantId != tenantId)
                throw new InvalidOperationException($"Cross-tenant write to {entry.Metadata.ClrType.Name} was blocked.");
        }

        foreach (var entry in ChangeTracker.Entries<TenantEntity>().Where(e => e.State == EntityState.Added))
            entry.Entity.CreatedByUserId ??= currentUser.UserId;
    }

    private static readonly HashSet<Type> NotAudited =
        [typeof(AuditLog), typeof(EmailMessage), typeof(Notification), typeof(PushDevice), typeof(PasswordResetToken), typeof(TenantCounter), typeof(Batch), typeof(TenantLogo), typeof(AuditFlagReview), typeof(AiCreditEntry), typeof(AiCreditAccount), typeof(TeachingSessionInk), typeof(LectureAttendance), typeof(LectureCourse), typeof(LectureChapter),
        typeof(Infrastructure.Usage.UsageHour), typeof(Infrastructure.Usage.UsageUserHour), typeof(Infrastructure.Usage.UsagePeakHour), typeof(Infrastructure.Usage.DatabaseSizeDay)];

    /// <summary>Bookkeeping columns whose changes are noise in an audit trail.</summary>
    private static readonly HashSet<string> SkippedProperties =
    [
        nameof(AppUser.SecurityStamp), nameof(AppUser.FailedLoginCount), nameof(AppUser.LockoutEndUtc),
        nameof(AppUser.LastLoginAtUtc), nameof(Subscription.UpdatedAtUtc), nameof(Tenant.CheckInSecret),
        // A file's bytes: the log keeps its name, type and size instead.
        nameof(ExpenseProof.Data),
        // A deck's notes and slides are large and change on every save; the log keeps who changed which deck and when.
        nameof(TeachingDeck.Notes), nameof(TeachingDeck.SlidesJson),
        // A class's copy of the slides, and the count of written slides that changes as the teacher writes.
        nameof(TeachingSession.SnapshotJson), nameof(TeachingSession.InkSlides)
    ];

    private void AddAuditEntries()
    {
        var logs = new List<AuditLog>();
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (NotAudited.Contains(entry.Metadata.ClrType)) continue;

            var changes = DescribeChanges(entry);
            if (changes.Count == 0) continue;

            logs.Add(new AuditLog
            {
                TenantId = (entry.Entity as ITenantOwned)?.TenantId ?? (entry.Entity as AppUser)?.TenantId,
                UserId = currentUser.UserId,
                UserName = currentUser.UserName,
                Action = ActionName(entry),
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = AuditEntityId(entry),
                Changes = JsonSerializer.Serialize(changes),
                IpAddress = currentUser.IpAddress
            });
        }
        AuditLogs.AddRange(logs);
    }

    /// <summary>
    /// The row's key as text. In a composite key (a link such as course ↔ subject) the tenant part is left out:
    /// the log row already records the tenant, and two ids fit the column where three would not.
    /// </summary>
    private static string AuditEntityId(EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey()!.Properties;
        var parts = key.Count > 1 ? key.Where(p => p.Name != nameof(ITenantOwned.TenantId)) : key;
        return string.Join(",", parts.Select(p => entry.Property(p.Name).CurrentValue));
    }

    private static string ActionName(EntityEntry entry) => entry.State switch
    {
        EntityState.Added => "Created",
        EntityState.Deleted => "Deleted",
        _ when entry.Entity is LedgerEntry { Status: LedgerStatus.Voided } && entry.Property(nameof(LedgerEntry.Status)).IsModified => "Voided",
        _ => "Updated"
    };

    private static Dictionary<string, object?> DescribeChanges(EntityEntry entry)
    {
        var changes = new Dictionary<string, object?>();
        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (SkippedProperties.Contains(name)) continue;
            var secret = name == nameof(AppUser.PasswordHash);

            if (entry.State == EntityState.Modified)
            {
                if (!property.IsModified || Equals(property.OriginalValue, property.CurrentValue)) continue;
                changes[name] = secret ? "[changed]" : new { old = Plain(property.OriginalValue), @new = Plain(property.CurrentValue) };
            }
            else if (!secret)
            {
                changes[name] = Plain(entry.State == EntityState.Deleted ? property.OriginalValue : property.CurrentValue);
            }
        }
        return changes;
    }

    private static object? Plain(object? value) => value switch
    {
        Enum e => e.ToString(),
        DateOnly d => d.ToString("yyyy-MM-dd"),
        _ => value
    };
}
