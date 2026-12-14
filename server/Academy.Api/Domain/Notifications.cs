namespace Academy.Api.Domain;

public enum PushStatus { Pending, Sent, NoDevice, Off, Failed }

/// <summary>
/// One message to one login: it shows under the bell in the web app and, when the login has the phone app, also pops up
/// on the phone. The row is also the push outbox: <see cref="Push"/> says whether the phone has been told yet.
/// </summary>
public sealed class Notification : TenantEntity
{
    public Guid UserId { get; set; }
    /// <summary>What it is about, for the icon: Fees, Payment, Marks, ReportCard, Attendance, Leave, Homework, Notice.</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>The page it opens, inside this app (for example /student/homework).</summary>
    public string? Link { get; set; }
    /// <summary>The student it is about, when there is one.</summary>
    public Guid? StudentId { get; set; }
    public DateTime? ReadAtUtc { get; set; }
    public PushStatus Push { get; set; } = PushStatus.Pending;
    public int PushAttempts { get; set; }
}

/// <summary>A phone with the app installed and signed in: where that login's notifications are pushed.</summary>
public sealed class PushDevice : Entity
{
    public Guid? TenantId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>The address Firebase (Android) or Apple (iPhone) gave this install. A token belongs to one login at a time.</summary>
    public string Token { get; set; } = "";
    /// <summary>android or ios.</summary>
    public string Platform { get; set; } = "";
    public DateTime LastSeenAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>A notice the office sent, kept so the office can see what went out and to whom.</summary>
public sealed class Notice : TenantEntity
{
    public string Audience { get; set; } = "";
    /// <summary>Who it went to, in words (for example "Students of JEE 2027 Batch").</summary>
    public string AudienceLabel { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public int Recipients { get; set; }
    public string SentByName { get; set; } = "";
}

public static class NotificationLimits
{
    public const int MaxTitle = 120;
    public const int MaxBody = 600;
    public const int MaxToken = 512;
}
