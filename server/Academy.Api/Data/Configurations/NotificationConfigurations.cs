using Academy.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Academy.Api.Data.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> e)
    {
        e.ToTable("notifications");
        e.HasCreatedAt();
        // The bell: a login's newest messages, and how many are unread.
        e.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAtUtc });
        // The push sender's queue.
        e.HasIndex(x => new { x.Push, x.CreatedAtUtc });
        e.Property(x => x.Kind).HasMaxLength(Columns.EnumText);
        e.Property(x => x.Title).HasMaxLength(NotificationLimits.MaxTitle);
        e.Property(x => x.Body).HasMaxLength(NotificationLimits.MaxBody);
        e.Property(x => x.Link).HasMaxLength(200);
        e.Property(x => x.Push).IsEnumText();
        e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PushDeviceConfiguration : IEntityTypeConfiguration<PushDevice>
{
    public void Configure(EntityTypeBuilder<PushDevice> e)
    {
        e.ToTable("push_devices");
        e.HasCreatedAt();
        e.HasIndex(x => x.Token).IsUnique();
        e.HasIndex(x => x.UserId);
        e.Property(x => x.Token).HasMaxLength(NotificationLimits.MaxToken);
        e.Property(x => x.Platform).HasMaxLength(Columns.EnumText);
        e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NoticeConfiguration : IEntityTypeConfiguration<Notice>
{
    public void Configure(EntityTypeBuilder<Notice> e)
    {
        e.ToTable("notices");
        e.HasCreatedAt();
        e.HasIndex(x => new { x.TenantId, x.CreatedAtUtc });
        e.Property(x => x.Audience).HasMaxLength(80);
        e.Property(x => x.AudienceLabel).HasMaxLength(200);
        e.Property(x => x.Title).HasMaxLength(NotificationLimits.MaxTitle);
        e.Property(x => x.Body).HasMaxLength(NotificationLimits.MaxBody);
        e.Property(x => x.SentByName).HasMaxLength(Columns.Name);
    }
}
