using Academy.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Academy.Api.Data.Configurations;

internal static class Columns
{
    public const int Money = 14;
    public const int Name = 150;
    public const int Email = 240;
    public const int Phone = 32;
    public const int Notes = 1200;
    public const int EnumText = 20;
    public const int Method = 30;

    public static void HasCreatedAt<T>(this EntityTypeBuilder<T> builder) where T : Entity =>
        builder.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now()");

    public static PropertyBuilder<decimal> IsMoney(this PropertyBuilder<decimal> property) => property.HasPrecision(Money, 2);

    public static PropertyBuilder<TEnum> IsEnumText<TEnum>(this PropertyBuilder<TEnum> property) where TEnum : struct, Enum =>
        property.HasConversion<string>().HasMaxLength(EnumText);
}

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> e)
    {
        e.ToTable("tenants");
        e.HasCreatedAt();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.Code).HasMaxLength(40);
        e.Property(x => x.Name).HasMaxLength(Columns.Name);
        e.Property(x => x.Status).IsEnumText();
        e.Property(x => x.ExpenseProofRequiredAbove).HasPrecision(Columns.Money, 2);
        e.Property(x => x.LargeAmountAlert).IsMoney();
        e.Property(x => x.ContactName).HasMaxLength(Columns.Name);
        e.Property(x => x.ContactEmail).HasMaxLength(Columns.Email);
        e.Property(x => x.ContactPhone).HasMaxLength(Columns.Phone);
        e.Property(x => x.SuspensionReason).HasMaxLength(500);
        e.Property(x => x.Tagline).HasMaxLength(120);
        e.Property(x => x.CheckInSecret).HasMaxLength(64);
        e.Property(x => x.EmailSenderName).HasMaxLength(100);
        e.Property(x => x.ReplyToEmail).HasMaxLength(Columns.Email);
        e.Property(x => x.WebsiteUrl).HasMaxLength(Features.BrandingEndpoints.MaxWebsiteLength);
        e.Property(x => x.ShortAddress).HasMaxLength(Features.BrandingEndpoints.MaxShortAddressLength);
        e.Property(x => x.PublicPhone).HasMaxLength(Features.BrandingEndpoints.MaxPublicPhoneLength);
        e.Property(x => x.AiDefaultTier).HasMaxLength(20);
    }
}

internal sealed class TenantLogoConfiguration : IEntityTypeConfiguration<TenantLogo>
{
    public void Configure(EntityTypeBuilder<TenantLogo> e)
    {
        e.ToTable("tenant_logos");
        e.HasKey(x => x.TenantId);
        e.Property(x => x.ContentType).HasMaxLength(40);
        e.ToTable(t => t.HasCheckConstraint("ck_tenant_logos_size", $"octet_length(data) <= {TenantLogo.MaxBytes}"));
    }
}

internal sealed class PlanConfiguration : IEntityTypeConfiguration<Plan>
{
    public void Configure(EntityTypeBuilder<Plan> e)
    {
        e.ToTable("plans");
        e.HasCreatedAt();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.Code).HasMaxLength(40);
        e.Property(x => x.Name).HasMaxLength(Columns.Name);
        e.Property(x => x.Description).HasMaxLength(500);
        e.Property(x => x.Price).IsMoney();
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.Property(x => x.Interval).IsEnumText();
        e.Property(x => x.AiTiers).HasMaxLength(60);
        e.Property(x => x.AiTopUpPrice).IsMoney();
    }
}

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> e)
    {
        e.ToTable("subscriptions");
        e.HasCreatedAt();
        e.HasIndex(x => x.TenantId).IsUnique();
        // The billing job scans by period end, across all tenants.
        e.HasIndex(x => new { x.Status, x.CurrentPeriodEnd });
        e.Property(x => x.Status).IsEnumText();
        e.Property(x => x.Price).IsMoney();
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.Property(x => x.Interval).IsEnumText();
        e.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SubscriptionInvoiceConfiguration : IEntityTypeConfiguration<SubscriptionInvoice>
{
    public void Configure(EntityTypeBuilder<SubscriptionInvoice> e)
    {
        e.ToTable("subscription_invoices");
        e.HasCreatedAt();
        e.HasIndex(x => x.InvoiceNumber).IsUnique();
        e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc });
        e.HasIndex(x => new { x.Status, x.DueOn });
        e.HasIndex(x => x.ProviderOrderId);
        // One live invoice per period makes invoice generation safe to retry and to run on several servers.
        // AI credit top-ups are bills of their own, outside the periods.
        e.HasIndex(x => new { x.SubscriptionId, x.PeriodStart }).IsUnique().HasFilter("status <> 'Void' AND ai_credits IS NULL");
        e.Property(x => x.InvoiceNumber).HasMaxLength(30);
        e.Property(x => x.PlanName).HasMaxLength(Columns.Name);
        e.Property(x => x.Amount).IsMoney();
        e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        e.Property(x => x.Status).IsEnumText();
        e.Property(x => x.PaymentMethod).HasMaxLength(Columns.Method);
        e.Property(x => x.ProviderOrderId).HasMaxLength(80);
        e.Property(x => x.ProviderPaymentId).HasMaxLength(80);
        e.Property(x => x.Notes).HasMaxLength(Columns.Notes);
        e.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> e)
    {
        e.ToTable("app_users");
        e.HasCreatedAt();
        e.HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
        // NULLs are distinct in a unique index, so platform owners need their own rule.
        e.HasIndex(x => x.Email).IsUnique().HasFilter("tenant_id IS NULL");
        e.Property(x => x.Email).HasMaxLength(Columns.Email);
        e.Property(x => x.DisplayName).HasMaxLength(140);
        e.Property(x => x.Role).HasMaxLength(20);
        e.Property(x => x.SecurityStamp).HasMaxLength(32);
        e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        // One portal login per faculty member.
        e.HasIndex(x => x.FacultyId).IsUnique().HasFilter("faculty_id IS NOT NULL");
        e.HasOne<Faculty>().WithMany().HasForeignKey(x => x.FacultyId).OnDelete(DeleteBehavior.Restrict);
        // One portal login per student.
        e.HasIndex(x => x.StudentId).IsUnique().HasFilter("student_id IS NOT NULL");
        e.HasOne<Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PasswordResetTokenConfiguration : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(EntityTypeBuilder<PasswordResetToken> e)
    {
        e.ToTable("password_reset_tokens");
        e.HasCreatedAt();
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.Property(x => x.TokenHash).HasMaxLength(64);
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SignInKeyConfiguration : IEntityTypeConfiguration<Infrastructure.Auth.SignInKey>
{
    public void Configure(EntityTypeBuilder<Infrastructure.Auth.SignInKey> e)
    {
        e.ToTable("sign_in_keys");
        e.Property(x => x.FriendlyName).HasMaxLength(200);
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> e)
    {
        e.ToTable("audit_logs");
        e.Property(x => x.Id).UseIdentityAlwaysColumn();
        e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now()");
        e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc });
        e.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId });
        e.Property(x => x.UserName).HasMaxLength(140);
        e.Property(x => x.Action).HasMaxLength(40);
        e.Property(x => x.EntityType).HasMaxLength(80);
        e.Property(x => x.EntityId).HasMaxLength(80);
        e.Property(x => x.Changes).HasColumnType("jsonb");
        e.Property(x => x.IpAddress).HasMaxLength(45);
    }
}

internal sealed class AuditFlagReviewConfiguration : IEntityTypeConfiguration<AuditFlagReview>
{
    public void Configure(EntityTypeBuilder<AuditFlagReview> e)
    {
        e.ToTable("audit_flag_reviews");
        e.HasKey(x => new { x.TenantId, x.Key });
        e.Property(x => x.Key).HasMaxLength(160);
        e.Property(x => x.ReviewedByName).HasMaxLength(140);
    }
}

internal sealed class UsageHourConfiguration : IEntityTypeConfiguration<Infrastructure.Usage.UsageHour>
{
    public void Configure(EntityTypeBuilder<Infrastructure.Usage.UsageHour> e)
    {
        e.ToTable("usage_hours");
        e.HasKey(x => new { x.HourUtc, x.TenantId, x.Feature, x.Role, x.Device });
        e.HasIndex(x => new { x.TenantId, x.HourUtc });
        e.Property(x => x.Feature).HasMaxLength(60);
        e.Property(x => x.Role).HasMaxLength(20);
        e.Property(x => x.Device).HasMaxLength(10);
    }
}

internal sealed class UsageUserHourConfiguration : IEntityTypeConfiguration<Infrastructure.Usage.UsageUserHour>
{
    public void Configure(EntityTypeBuilder<Infrastructure.Usage.UsageUserHour> e)
    {
        e.ToTable("usage_user_hours");
        e.HasKey(x => new { x.HourUtc, x.UserId });
        e.HasIndex(x => new { x.TenantId, x.HourUtc });
    }
}

internal sealed class UsagePeakHourConfiguration : IEntityTypeConfiguration<Infrastructure.Usage.UsagePeakHour>
{
    public void Configure(EntityTypeBuilder<Infrastructure.Usage.UsagePeakHour> e)
    {
        e.ToTable("usage_peak_hours");
        e.HasKey(x => x.HourUtc);
    }
}

internal sealed class DatabaseSizeDayConfiguration : IEntityTypeConfiguration<Infrastructure.Usage.DatabaseSizeDay>
{
    public void Configure(EntityTypeBuilder<Infrastructure.Usage.DatabaseSizeDay> e)
    {
        e.ToTable("database_size_days");
        e.HasKey(x => x.Date);
    }
}

internal sealed class PlatformSettingConfiguration : IEntityTypeConfiguration<PlatformSetting>
{
    public void Configure(EntityTypeBuilder<PlatformSetting> e)
    {
        e.ToTable("platform_settings");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(60);
        e.Property(x => x.Value).HasMaxLength(400);
    }
}

internal sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> e)
    {
        e.ToTable("email_outbox");
        e.HasCreatedAt();
        e.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
        e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc });
        e.Property(x => x.ToAddress).HasMaxLength(Columns.Email);
        e.Property(x => x.Subject).HasMaxLength(200);
        e.Property(x => x.Category).HasMaxLength(40);
        e.Property(x => x.Status).IsEnumText();
        e.Property(x => x.LastError).HasMaxLength(1000);
        e.Property(x => x.HtmlBody).HasColumnType("text");
    }
}

internal sealed class BatchConfiguration : IEntityTypeConfiguration<Batch>
{
    public void Configure(EntityTypeBuilder<Batch> e)
    {
        e.ToTable("batches");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(120).IsRequired();
        e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now()").IsRequired();
    }
}
