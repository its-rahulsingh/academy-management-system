namespace Academy.Api.Domain;

public sealed class Course : TenantEntity
{
    public string Name { get; set; } = "";
    public decimal Fee { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>
/// An entry in the academy's subject master (Physics, Chemistry…). Courses list the subjects they teach,
/// tests are set in one of their course's subjects, and faculty are linked to the subjects they teach.
/// A subject in use is made inactive rather than deleted, so history keeps its name.
/// </summary>
public sealed class Subject : TenantEntity
{
    public const int MaxNameLength = 100;
    public const int MaxCodeLength = 12;

    public string Name { get; set; } = "";
    /// <summary>Optional short form, e.g. "PHY".</summary>
    public string Code { get; set; } = "";
    public bool Active { get; set; } = true;
    /// <summary>How slides for this subject are laid out: one of <see cref="SlideFormats"/>.</summary>
    public string SlideFormat { get; set; } = SlideFormats.Theory;
    /// <summary>The academy's own extra instructions for this subject's slides, e.g. "End every chapter with 5 practice sums".</summary>
    public string SlideGuide { get; set; } = "";
    public const int MaxSlideGuideLength = 600;
    /// <summary>How decks for this subject teach by default: one of <see cref="DeckStyles"/>. The teacher can pick another.</summary>
    public string DeckStyle { get; set; } = DeckStyles.Mixed;
}

/// <summary>
/// What a deck is for. Teach: explanations shown on the slides, like a school presentation. Practice: questions with the
/// answers kept for the teacher, worked on the board. Mixed: teach each topic, then a few questions on it.
/// </summary>
public static class DeckStyles
{
    public const string Teach = "teach";
    public const string Practice = "practice";
    public const string Mixed = "mixed";
    public static readonly string[] All = [Teach, Practice, Mixed];
}

/// <summary>Slide formats for subjects: what the AI and the built-in rules lean on when making slides.</summary>
public static class SlideFormats
{
    /// <summary>Maths, Physics, Chemistry, Accounts: formulas, worked examples, derivations, practice problems.</summary>
    public const string Numericals = "numericals";
    /// <summary>Biology, Geography: labelled diagrams, key terms, short explanations, quick checks.</summary>
    public const string Diagrams = "diagrams";
    /// <summary>English, History, languages: key points, definitions, examples, passages, summaries.</summary>
    public const string Theory = "theory";

    public static readonly string[] All = [Numericals, Diagrams, Theory];

    /// <summary>A sensible format from a subject's name, for new subjects and older ones.</summary>
    public static string Guess(string subject) => subject.Trim().ToLowerInvariant() switch
    {
        var s when s.Contains("math") || s.Contains("phys") || s.Contains("chem") || s.Contains("account") || s.Contains("statistic") => Numericals,
        var s when s.Contains("bio") || s.Contains("geog") || s.Contains("botany") || s.Contains("zoology") || s.Contains("science") => Diagrams,
        _ => Theory
    };
}

/// <summary>A subject taught in a course.</summary>
public sealed class CourseSubject : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid CourseId { get; set; }
    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = null!;
}

/// <summary>A subject a faculty member teaches.</summary>
public sealed class FacultySubject : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid FacultyId { get; set; }
    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = null!;
}

/// <summary>
/// An academy's academic year. Each academy sets its own dates, because academies start their year in
/// different months. A year whose end date has passed is closed and its dates can no longer change.
/// </summary>
public sealed class AcademicYear : TenantEntity
{
    public string Name { get; set; } = "";
    public DateOnly StartDate { get; set; }
    /// <summary>Last day of the year, inclusive.</summary>
    public DateOnly EndDate { get; set; }

    public bool IsClosedOn(DateOnly today) => EndDate < today;

    public bool Contains(DateOnly date) => date >= StartDate && date <= EndDate;

    /// <summary>The default first year for a new academy: April to March, the common Indian academic and financial year.</summary>
    public static AcademicYear DefaultFor(Guid tenantId, DateOnly today)
    {
        var startYear = today.Month >= 4 ? today.Year : today.Year - 1;
        return new AcademicYear
        {
            TenantId = tenantId,
            Name = $"{startYear}-{(startYear + 1) % 100:D2}",
            StartDate = new DateOnly(startYear, 4, 1),
            EndDate = new DateOnly(startYear + 1, 3, 31)
        };
    }
}

public sealed class Student : TenantEntity
{
    /// <summary>The academic year the student was admitted into. Lists of students are shown per year.</summary>
    public Guid AcademicYearId { get; set; }
    /// <summary>Set when the student was promoted from an earlier year: that year's record.</summary>
    public Guid? PreviousStudentId { get; set; }
    public AcademicYear AcademicYear { get; set; } = null!;
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public Guid CourseId { get; set; }
    public Course Course { get; set; } = null!;
    /// <summary>Fee agreed at admission. A snapshot: later course price changes do not alter it.</summary>
    public decimal FeeAmount { get; set; }
    public DateOnly AdmissionDate { get; set; }
    public string Remarks { get; set; } = "";
    public bool Active { get; set; } = true;
}

/// <summary>A student's application from the public admission form, waiting for the academy to approve or reject it.</summary>
public sealed class AdmissionApplication : TenantEntity
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public Guid CourseId { get; set; }
    public Course Course { get; set; } = null!;
    public string GuardianName { get; set; } = "";
    public string Address { get; set; } = "";
    public string Message { get; set; } = "";
    public AdmissionStatus Status { get; set; } = AdmissionStatus.Pending;
    /// <summary>The student created when the application was approved.</summary>
    public Guid? StudentId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    /// <summary>Why it was rejected; shown to staff only.</summary>
    public string ReviewNote { get; set; } = "";
    public string? IpAddress { get; set; }

    /// <summary>What the student record keeps of the fields the student table has no columns for.</summary>
    public string RemarksForStudent()
    {
        var parts = new List<string> { "Applied online" };
        if (GuardianName.Length > 0) parts.Add($"Guardian: {GuardianName}");
        if (Address.Length > 0) parts.Add($"Address: {Address}");
        if (Message.Length > 0) parts.Add($"Note: {Message}");
        return string.Join(". ", parts);
    }
}

public enum AdmissionStatus
{
    Pending,
    Approved,
    Rejected
}

public enum FacultyPayType
{
    /// <summary>A fixed amount agreed for the engagement (annual package or contract).</summary>
    Package,
    /// <summary>Paid for time taught: each logged session earns minutes × hourly rate.</summary>
    Hourly
}

public sealed class Faculty : TenantEntity
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Specialization { get; set; } = "";
    public FacultyPayType PayType { get; set; } = FacultyPayType.Package;
    /// <summary>The package amount. Used when <see cref="PayType"/> is Package.</summary>
    public decimal AgreedPayout { get; set; }
    /// <summary>Rate for one hour of teaching. Used when <see cref="PayType"/> is Hourly; copied onto each session.</summary>
    public decimal HourlyRate { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>What this teacher may do in the teaching studio. No access until the academy gives it.</summary>
    public TeachingAccess TeachingAccess { get; set; } = TeachingAccess.None;
}

/// <summary>Where a logged session stands. Only approved sessions count towards what a faculty member has earned.</summary>
public enum SessionReview
{
    /// <summary>Logged by staff, or submitted by the faculty member and approved.</summary>
    Approved,
    /// <summary>Submitted by the faculty member from the portal; waiting for staff to check it.</summary>
    Pending,
    Rejected
}

/// <summary>
/// Time an hourly faculty member taught. Time is kept in whole minutes, as academies record it ("85 min").
/// The rate is copied from the faculty member, so a later rate change does not re-price past sessions.
/// A ledger row: mistakes are voided, not edited. Sessions a faculty member submits from the portal
/// carry their in and out times and wait for approval before they count.
/// </summary>
public sealed class FacultySession : LedgerEntry
{
    public const int MaxMinutes = 24 * 60;

    public SessionReview Review { get; set; } = SessionReview.Approved;
    /// <summary>Class start and end, when the faculty member entered them. Minutes are worked out from these.</summary>
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public string ReviewNote { get; set; } = "";

    /// <summary>True when the session counts towards pay.</summary>
    public bool Counts => Status == LedgerStatus.Posted && Review == SessionReview.Approved;

    public Guid FacultyId { get; set; }
    public Faculty Faculty { get; set; } = null!;
    public DateOnly TaughtOn { get; set; }
    public int Minutes { get; set; }
    public decimal HourlyRate { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Optional: which of the faculty member's subjects the class was in.</summary>
    public Guid? SubjectId { get; set; }
    public Subject? Subject { get; set; }
    public string Topic { get; set; } = "";

    /// <summary>Pay for a session, to the paisa.</summary>
    public static decimal AmountFor(int minutes, decimal hourlyRate) =>
        decimal.Round(minutes * hourlyRate / 60m, 2, MidpointRounding.AwayFromZero);
}

/// <summary>How a faculty member proved they were at the academy when clocking in or out.</summary>
public enum ClockMethod
{
    /// <summary>Scanned the QR code an admin showed. Trusted: a class clocked in and out this way is approved at once.</summary>
    Qr,
    /// <summary>Their phone's location was inside the academy's geofence. The class waits for approval.</summary>
    Location,
    /// <summary>A staff member stopped a running class (e.g. the faculty member forgot to clock out).</summary>
    Staff,
    /// <summary>A class the faculty member forgot to clock into, entered afterwards. Always needs approval.</summary>
    Manual,
    /// <summary>Closed by the system at midnight because nobody clocked out. Needs its real end time.</summary>
    Auto
}

/// <summary>
/// One class from clock-in to clock-out. While <see cref="OutAtUtc"/> is null the class is running; clocking out
/// turns it into a <see cref="FacultySession"/> whose minutes come from the server's clock, never from typed times.
/// </summary>
public sealed class FacultyClock : TenantEntity
{
    public Guid FacultyId { get; set; }
    public Faculty Faculty { get; set; } = null!;
    public Guid? SubjectId { get; set; }
    public Subject? Subject { get; set; }

    public DateTime InAtUtc { get; set; }
    public ClockMethod InMethod { get; set; }
    /// <summary>The admin whose QR code was scanned.</summary>
    public Guid? InVerifiedByUserId { get; set; }
    public double? InLatitude { get; set; }
    public double? InLongitude { get; set; }
    public double? InAccuracyMeters { get; set; }
    public double? InDistanceMeters { get; set; }

    public DateTime? OutAtUtc { get; set; }
    public ClockMethod? OutMethod { get; set; }
    public Guid? OutVerifiedByUserId { get; set; }
    public double? OutLatitude { get; set; }
    public double? OutLongitude { get; set; }
    public double? OutAccuracyMeters { get; set; }
    public double? OutDistanceMeters { get; set; }

    /// <summary>
    /// When the class really ended, if that was entered by hand (a late clock-out, an admin stopping it, or an
    /// auto-closed class being completed). <see cref="OutAtUtc"/> keeps when the button was actually pressed.
    /// </summary>
    public DateTime? CorrectedEndUtc { get; set; }
    /// <summary>Why the class was entered by hand, for a forgotten clock-in.</summary>
    public string Reason { get; set; } = "";
    /// <summary>When the faculty member was emailed that the class was still running.</summary>
    public DateTime? ReminderSentAtUtc { get; set; }

    /// <summary>The teaching-time entry created at clock-out.</summary>
    public Guid? SessionId { get; set; }

    /// <summary>Closed at midnight by the system and still waiting for someone to enter when it really ended.</summary>
    public bool NeedsEndTime => OutMethod == ClockMethod.Auto && SessionId == null;
}

/// <summary>
/// One class held: who taught which subject to which courses, when, what was covered, which presentation was used,
/// and who attended. A faculty member's clock-in starts one (the clock gives the times); the office can also record
/// one by hand. Attendance rows are written when the roll is taken, one per student expected.
/// </summary>
public sealed class Lecture : TenantEntity
{
    /// <summary>The academy's local date of the class.</summary>
    public DateOnly Date { get; set; }
    public DateTime StartAtUtc { get; set; }
    /// <summary>Null while the class is running.</summary>
    public DateTime? EndAtUtc { get; set; }
    public Guid? FacultyId { get; set; }
    public Guid? SubjectId { get; set; }
    public string Topic { get; set; } = "";
    /// <summary>The clock-in that started it; null when recorded by the office.</summary>
    public Guid? ClockId { get; set; }
    /// <summary>The Teaching Studio class presented during it (slides and writing).</summary>
    public Guid? TeachingSessionId { get; set; }
    /// <summary>The Teaching Studio deck shown during it, even without writing.</summary>
    public Guid? DeckId { get; set; }
    /// <summary>How far into the deck the class got: the furthest slide shown (1 = the cover).</summary>
    public int SlidesShown { get; set; }
    /// <summary>Slides in the deck when it was shown, cover included.</summary>
    public int SlideCount { get; set; }
    public DateTime? RollTakenAtUtc { get; set; }
    public Guid? RollTakenByUserId { get; set; }
    /// <summary>Homework given in the class, shown to its students.</summary>
    public string Homework { get; set; } = "";
}

/// <summary>A weekly class in the timetable: this course, on this day and time, this subject and teacher.</summary>
public sealed class TimetableSlot : TenantEntity
{
    public Guid CourseId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public Guid? SubjectId { get; set; }
    public Guid? FacultyId { get; set; }
}

/// <summary>One chapter of a course's syllabus for a subject, in teaching order.</summary>
public sealed class SyllabusChapter : TenantEntity
{
    public Guid CourseId { get; set; }
    public Guid SubjectId { get; set; }
    public int Position { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Marked finished by hand; a chapter also counts as covered once a lecture covered it.</summary>
    public DateOnly? DoneOn { get; set; }
}

/// <summary>A chapter covered in a lecture.</summary>
public sealed class LectureChapter : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid LectureId { get; set; }
    public Guid ChapterId { get; set; }
}

/// <summary>A day the academy is closed: no lectures are expected.</summary>
public sealed class Holiday : TenantEntity
{
    public DateOnly Date { get; set; }
    public string Name { get; set; } = "";
}

public enum LeaveStatus { Pending, Approved, Rejected }

/// <summary>A student's leave. Approved leave marks them excused, not absent, in lectures on those days.</summary>
public sealed class StudentLeave : TenantEntity
{
    public Guid StudentId { get; set; }
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public string Reason { get; set; } = "";
    public LeaveStatus Status { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
}

/// <summary>A course (batch) taught in a lecture. Combined batches have several.</summary>
public sealed class LectureCourse : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid LectureId { get; set; }
    public Guid CourseId { get; set; }
}

/// <summary>Excused: on approved leave. Excused lectures do not count towards attendance either way.</summary>
public enum AttendanceMark
{
    Present,
    Absent,
    Late,
    Excused
}

/// <summary>One student's attendance at one lecture.</summary>
public sealed class LectureAttendance : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid LectureId { get; set; }
    public Guid StudentId { get; set; }
    public AttendanceMark Mark { get; set; }
}

public enum PaymentKind
{
    Payment,
    Refund
}

/// <summary>Money received from (Payment) or returned to (Refund) a student. Amount is always positive.</summary>
public sealed class StudentPayment : LedgerEntry
{
    public Guid StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public PaymentKind Kind { get; set; } = PaymentKind.Payment;
    /// <summary>Sequential per academy; printed on the receipt.</summary>
    public long ReceiptNumber { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "Cash";
    public DateOnly PaidOn { get; set; }
    public string Notes { get; set; } = "";
}

public enum AdjustmentKind
{
    Discount,
    Surcharge,
    /// <summary>The rest of a balance given up in a final settlement. Kept apart from discounts so reports show it.</summary>
    WriteOff
}

/// <summary>A change to what a student owes without touching the admission fee: scholarship, waiver, late fee.</summary>
public sealed class FeeAdjustment : LedgerEntry
{
    public Guid StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public AdjustmentKind Kind { get; set; } = AdjustmentKind.Discount;
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class FacultyPayout : LedgerEntry
{
    public Guid FacultyId { get; set; }
    public Faculty Faculty { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateOnly PaidOn { get; set; }
    public string Method { get; set; } = "Cash";
    public string Notes { get; set; } = "";
}

public sealed class Expense : LedgerEntry
{
    public string Title { get; set; } = "";
    public decimal Amount { get; set; }
    public string Category { get; set; } = "Other";
    public DateOnly SpentOn { get; set; }
    public string Method { get; set; } = "Cash";
    public string Notes { get; set; } = "";
}

/// <summary>
/// A bill, invoice or payment screenshot backing an expense: an image or a PDF, kept in the database because the
/// server's own disk does not survive a restart. Proof stays when the expense is voided, so the record is complete.
/// </summary>
public sealed class ExpenseProof : TenantEntity
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxPerExpense = 5;

    public Guid ExpenseId { get; set; }
    public Expense Expense { get; set; } = null!;
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int SizeBytes { get; set; }
    public byte[] Data { get; set; } = [];
}

/// <summary>
/// A teaching presentation made from a teacher's chapter notes: one question per slide, written on the board in class.
/// The slides are kept as JSON (see <see cref="Features.TeachingSlide"/>); each slide's answer is private to the teacher
/// and goes into the PowerPoint's presenter notes, never onto the slide itself.
/// </summary>
/// <summary>A teacher's right in the teaching studio, set on their faculty record.</summary>
public enum TeachingAccess
{
    /// <summary>No teaching studio at all.</summary>
    None,
    /// <summary>Opens and presents the slides shared with teachers, but cannot make or change any.</summary>
    View,
    /// <summary>Also makes slides, and edits and shares their own.</summary>
    Create
}

/// <summary>Who can see a deck besides its maker and the academy's Super Admins and Admins.</summary>
public enum DeckVisibility
{
    /// <summary>Only its maker (and Super Admins and Admins).</summary>
    Draft,
    /// <summary>Teachers with teaching studio access who teach the deck's subject: their reference for the chapter.</summary>
    Teachers,
    /// <summary>Those teachers, and the students of the deck's courses as study material.</summary>
    Students
}

public sealed class TeachingDeck : TenantEntity
{
    /// <summary>The subject from the subject master; <see cref="Subject"/> keeps its name for display.</summary>
    public Guid? SubjectId { get; set; }
    /// <summary>The syllabus chapter the deck teaches, from one of its courses' syllabus.</summary>
    public Guid? ChapterId { get; set; }
    public DeckVisibility Visibility { get; set; } = DeckVisibility.Draft;
    /// <summary>The chapter name.</summary>
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";
    /// <summary>Class, grade or course, e.g. "Class 11".</summary>
    public string ClassName { get; set; } = "";
    /// <summary>The label on every question slide, e.g. "QUESTION", "SOLVE", "CONCEPT CHECK".</summary>
    public string Pattern { get; set; } = "QUESTION";
    /// <summary>Accent colour as #rrggbb.</summary>
    public string Accent { get; set; } = "#f3c86b";
    /// <summary>"Dark" (blackboard) or "Light" (whiteboard).</summary>
    public string Theme { get; set; } = "Dark";
    /// <summary>The teacher's notes as text, kept so the deck can be converted again.</summary>
    public string Notes { get; set; } = "";
    /// <summary>What the teacher asked the AI for this deck ("JEE level, add 10 MCQs"); used again for AI changes.</summary>
    public string Instructions { get; set; } = "";
    public const int MaxInstructionsLength = 1500;
    public string SlidesJson { get; set; } = "[]";
    /// <summary>"AI" or "Rules": which converter made the slides.</summary>
    public string ConvertedBy { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>When the deck was last published to students. Null while it is private to the teacher.</summary>
    public DateTime? PublishedAtUtc { get; set; }
    /// <summary>Students also see each slide's answer. Off by default: answers stay private to the teacher.</summary>
    public bool ShareAnswers { get; set; }
}

/// <summary>
/// A class taught from a deck: a copy of the deck as it was presented and the teacher's pen writing on it,
/// saved slide by slide while presenting. Students of the deck's courses see it once the teacher shares it.
/// </summary>
public sealed class TeachingSession : TenantEntity
{
    public Guid DeckId { get; set; }
    /// <summary>Optional name, e.g. "Batch A". Empty shows the date.</summary>
    public string Title { get; set; } = "";
    /// <summary>The deck's look and slides when the class began (a SessionSnapshot), so later edits never move the writing.</summary>
    public string SnapshotJson { get; set; } = "{}";
    /// <summary>Students the deck is published to can see this class. Off by default.</summary>
    public bool Shared { get; set; }
    /// <summary>How many slides have writing on them.</summary>
    public int InkSlides { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>The pen writing on one slide of a class (slide 0 is the cover), as a JSON list of strokes.</summary>
public sealed class TeachingSessionInk : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid SessionId { get; set; }
    public int Slide { get; set; }
    public string StrokesJson { get; set; } = "[]";
}

/// <summary>A course whose students can read a published teaching deck in their portal.</summary>
public sealed class TeachingDeckCourse : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DeckId { get; set; }
    public Guid CourseId { get; set; }
}

public enum AiCreditKind
{
    /// <summary>Reserved while a conversion runs; closed by its charge or refund.</summary>
    Hold,
    /// <summary>What a finished AI conversion actually cost.</summary>
    Charge,
    /// <summary>A hold given back because the AI failed.</summary>
    Refund,
    /// <summary>Credits the academy bought. They roll over until used.</summary>
    TopUp,
    /// <summary>Credits the platform owner gave the academy. They roll over until used.</summary>
    Grant
}

/// <summary>
/// One line of an academy's AI credit ledger. Lines are only ever added (a hold is closed, never deleted),
/// so every credit can be traced. 1 credit is ₹1 of real AI cost.
/// </summary>
public sealed class AiCreditEntry : TenantEntity
{
    public AiCreditKind Kind { get; set; }
    /// <summary>Always positive: used or reserved for Hold/Charge, given back for Refund, added for TopUp/Grant.</summary>
    public decimal Credits { get; set; }
    /// <summary>quick, balanced or best, for AI work.</summary>
    public string Tier { get; set; } = "";
    public string Model { get; set; } = "";
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    /// <summary>What Anthropic charges for this conversion, in US dollars.</summary>
    public decimal CostUsd { get; set; }
    /// <summary>The chapter, or what the credits were for.</summary>
    public string Title { get; set; } = "";
    /// <summary>A hold still waiting for its conversion to finish. Old open holds (a crashed server) stop counting.</summary>
    public bool Open { get; set; }
    /// <summary>For a charge or refund: the hold it closes.</summary>
    public Guid? HoldId { get; set; }
}

/// <summary>
/// An academy's running AI credit balance, one row per academy. Locked (select … for update) for the moment
/// credits are held or charged, so two teachers converting at once cannot spend the same credits.
/// </summary>
public sealed class AiCreditAccount : ITenantOwned
{
    public Guid TenantId { get; set; }
    /// <summary>The month <see cref="MonthlyUsed"/> belongs to (its start, India time, in UTC).</summary>
    public DateTime MonthStartUtc { get; set; }
    /// <summary>Credits of the plan's monthly allowance used this month. It can start above 0 when last month went over.</summary>
    public decimal MonthlyUsed { get; set; }
    /// <summary>Bought and granted credits not used yet.</summary>
    public decimal TopUpBalance { get; set; }
    /// <summary>Credits used beyond everything this month (the last conversion is allowed to finish); taken from next month.</summary>
    public decimal Debt { get; set; }
    /// <summary>The month the 80% warning was emailed, so it goes once a month.</summary>
    public DateTime? WarnedMonthStartUtc { get; set; }
}

public sealed class AcademyTest : TenantEntity
{
    public string Title { get; set; } = "";
    /// <summary>One of the course's subjects, from the subject master.</summary>
    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = null!;
    public Guid CourseId { get; set; }
    public Course Course { get; set; } = null!;
    public decimal MaxMarks { get; set; }
    public DateOnly TestDate { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class TestResult : TenantEntity
{
    public Guid TestId { get; set; }
    public AcademyTest Test { get; set; } = null!;
    public Guid StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public decimal Marks { get; set; }
    public string Remarks { get; set; } = "";
}

/// <summary>Per-academy sequence (for example receipt numbers) advanced atomically in SQL.</summary>
public sealed class TenantCounter : ITenantOwned
{
    public const string Receipt = "receipt";

    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public long NextValue { get; set; } = 1;
}
