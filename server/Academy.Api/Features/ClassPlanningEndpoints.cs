using Academy.Api.Infrastructure.Push;
using System.Globalization;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// What should happen, next to what did (<see cref="LectureEndpoints"/>): the weekly timetable, each course's
/// syllabus chapters, the academy's holidays and students' leave. Managed by Super Admins, Admins and Staff.
/// </summary>
public static class ClassPlanningEndpoints
{
    public sealed record SlotRequest(Guid CourseId, int Day, string? StartTime, string? EndTime, Guid? SubjectId, Guid? FacultyId);
    public sealed record ChaptersRequest(Guid CourseId, Guid SubjectId, List<string>? Titles);
    public sealed record ChapterRequest(string? Title, bool Done);
    public sealed record HolidayRequest(DateOnly? Date, string? Name);
    public sealed record LeaveRequest(Guid StudentId, DateOnly? FromDate, DateOnly? ToDate, string? Reason);
    public sealed record OwnLeaveRequest(DateOnly? FromDate, DateOnly? ToDate, string? Reason);
    public sealed record DecideRequest(bool Approve);

    /// <summary>Attendance below this percentage is flagged.</summary>
    public const int LowAttendancePercent = 75;

    public static void MapClassPlanningEndpoints(this RouteGroupBuilder academy)
    {
        var timetable = academy.MapGroup("/timetable");
        timetable.MapGet("", Timetable).RequirePermission(Permissions.LecturesManage);
        timetable.MapPost("", AddSlot).RequirePermission(Permissions.LecturesManage);
        timetable.MapPut("/{id:guid}", UpdateSlot).RequirePermission(Permissions.LecturesManage);
        timetable.MapDelete("/{id:guid}", DeleteSlot).RequirePermission(Permissions.LecturesManage);
        timetable.MapGet("/mine", MyTimetable).RequirePermission(Permissions.FacultyPortal);

        var syllabus = academy.MapGroup("/syllabus");
        syllabus.MapGet("", Syllabus).RequirePermission(Permissions.LecturesManage);
        syllabus.MapPost("", AddChapters).RequirePermission(Permissions.LecturesManage);
        syllabus.MapPut("/{id:guid}", UpdateChapter).RequirePermission(Permissions.LecturesManage);
        syllabus.MapPost("/{id:guid}/move", MoveChapter).RequirePermission(Permissions.LecturesManage);
        syllabus.MapDelete("/{id:guid}", DeleteChapter).RequirePermission(Permissions.LecturesManage);

        var holidays = academy.MapGroup("/holidays");
        holidays.MapGet("", Holidays).RequirePermission(Permissions.LecturesManage);
        holidays.MapPost("", AddHoliday).RequirePermission(Permissions.LecturesManage);
        holidays.MapDelete("/{id:guid}", DeleteHoliday).RequirePermission(Permissions.LecturesManage);

        var leaves = academy.MapGroup("/leaves");
        leaves.MapGet("", Leaves).RequirePermission(Permissions.LecturesManage);
        leaves.MapPost("", AddLeave).RequirePermission(Permissions.LecturesManage);
        leaves.MapPost("/{id:guid}/decide", Decide).RequirePermission(Permissions.LecturesManage);
        leaves.MapDelete("/{id:guid}", DeleteLeave).RequirePermission(Permissions.LecturesManage);

        var portal = academy.MapGroup("/me/student").RequirePermission(Permissions.StudentPortal);
        portal.MapGet("/leaves", OwnLeaves);
        portal.MapPost("/leaves", RequestLeave);
    }

    internal static string Hm(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static TimeOnly? ParseTime(string? text) =>
        TimeOnly.TryParseExact((text ?? "").Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    // ---- Timetable ----

    internal sealed record SlotRow(Guid Id, Guid CourseId, string CourseName, DayOfWeek Day, TimeOnly StartTime, TimeOnly EndTime,
        Guid? SubjectId, string? SubjectName, Guid? FacultyId, string? FacultyName);

    internal static Task<List<SlotRow>> SlotsAsync(AcademyDbContext db, CancellationToken ct, Guid? facultyId = null, Guid? courseId = null) =>
        db.TimetableSlots.AsNoTracking()
            .Where(s => (facultyId == null || s.FacultyId == facultyId) && (courseId == null || s.CourseId == courseId))
            .OrderBy(s => s.Day).ThenBy(s => s.StartTime)
            .Select(s => new SlotRow(s.Id, s.CourseId,
                db.Courses.Where(c => c.Id == s.CourseId).Select(c => c.Name).FirstOrDefault() ?? "",
                s.Day, s.StartTime, s.EndTime, s.SubjectId,
                db.Subjects.Where(x => x.Id == s.SubjectId).Select(x => x.Name).FirstOrDefault(),
                s.FacultyId,
                db.Faculty.Where(f => f.Id == s.FacultyId).Select(f => f.FullName).FirstOrDefault()))
            .ToListAsync(ct);

    internal static object SlotJson(SlotRow s) => new
    {
        id = s.Id, courseId = s.CourseId, courseName = s.CourseName, day = (int)s.Day, startTime = Hm(s.StartTime), endTime = Hm(s.EndTime),
        subjectId = s.SubjectId, subjectName = s.SubjectName, facultyId = s.FacultyId, facultyName = s.FacultyName
    };

    private static async Task<IResult> Timetable(AcademyDbContext db, CancellationToken ct) =>
        Results.Ok((await SlotsAsync(db, ct)).Select(SlotJson));

    private static async Task<IResult> MyTimetable(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var facultyId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FacultyId).FirstOrDefaultAsync(ct);
        if (facultyId is null) return ApiResults.Error(StatusCodes.Status403Forbidden, "This login is not linked to a faculty record.");
        return Results.Ok((await SlotsAsync(db, ct, facultyId)).Select(SlotJson));
    }

    private static async Task<(TimeOnly Start, TimeOnly End, IResult? Error)> CheckSlotAsync(AcademyDbContext db, SlotRequest r, Guid? id, CancellationToken ct)
    {
        if (r.Day is < 0 or > 6) return (default, default, ApiResults.Bad("Pick the day of the week."));
        if (ParseTime(r.StartTime) is not { } start || ParseTime(r.EndTime) is not { } end)
            return (default, default, ApiResults.Bad("Enter the start and end time, e.g. 09:00 and 10:00."));
        if (end <= start) return (default, default, ApiResults.Bad("The end time must be after the start time."));
        if (!await db.Courses.AnyAsync(c => c.Id == r.CourseId && c.Active, ct)) return (default, default, ApiResults.Bad("Pick a course from the list."));
        if (r.SubjectId is { } s && !await db.Subjects.AnyAsync(x => x.Id == s, ct)) return (default, default, ApiResults.Bad("Pick a subject from the list."));
        if (r.FacultyId is { } f && !await db.Faculty.AnyAsync(x => x.Id == f, ct)) return (default, default, ApiResults.Bad("Pick a teacher from the list."));
        var day = (DayOfWeek)r.Day;
        var overlapping = db.TimetableSlots.Where(x => x.Id != id && x.Day == day && x.StartTime < end && start < x.EndTime);
        if (await overlapping.AnyAsync(x => x.CourseId == r.CourseId, ct))
            return (default, default, ApiResults.Conflict("This course already has a class at that time."));
        if (r.FacultyId is { } teacher && await overlapping.AnyAsync(x => x.FacultyId == teacher && x.CourseId != r.CourseId
                && !(x.StartTime == start && x.EndTime == end && x.SubjectId == r.SubjectId), ct))
            return (default, default, ApiResults.Conflict("This teacher is already teaching another class at that time."));
        return (start, end, null);
    }

    private static async Task<IResult> AddSlot(SlotRequest request, AcademyDbContext db, CancellationToken ct)
    {
        var (start, end, error) = await CheckSlotAsync(db, request, null, ct);
        if (error is not null) return error;
        if (await db.TimetableSlots.CountAsync(ct) >= 2000) return ApiResults.Bad("The timetable is full.");
        var slot = new TimetableSlot
        {
            CourseId = request.CourseId, Day = (DayOfWeek)request.Day, StartTime = start, EndTime = end,
            SubjectId = request.SubjectId, FacultyId = request.FacultyId
        };
        db.TimetableSlots.Add(slot);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { slot.Id });
    }

    private static async Task<IResult> UpdateSlot(Guid id, SlotRequest request, AcademyDbContext db, CancellationToken ct)
    {
        var slot = await db.TimetableSlots.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (slot is null) return Results.NotFound();
        var (start, end, error) = await CheckSlotAsync(db, request, id, ct);
        if (error is not null) return error;
        slot.CourseId = request.CourseId;
        slot.Day = (DayOfWeek)request.Day;
        slot.StartTime = start;
        slot.EndTime = end;
        slot.SubjectId = request.SubjectId;
        slot.FacultyId = request.FacultyId;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { slot.Id });
    }

    private static async Task<IResult> DeleteSlot(Guid id, AcademyDbContext db, CancellationToken ct)
    {
        var slot = await db.TimetableSlots.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (slot is null) return Results.NotFound();
        db.TimetableSlots.Remove(slot);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>
    /// Matches the timetable of a day to the lectures held. A lecture counts for a slot when it has the slot's course
    /// and started between half an hour before the slot and its end. Returns, per slot, the lecture held (if any).
    /// </summary>
    internal static List<(SlotRow Slot, Guid? LectureId, int LateMinutes)> MatchSlots(
        IEnumerable<SlotRow> slots, IEnumerable<(Guid Id, DateTime StartAtUtc, IReadOnlyCollection<Guid> Courses)> lectures, DateOnly date)
    {
        var list = lectures.ToList();
        var used = new HashSet<(Guid, Guid)>();
        var result = new List<(SlotRow, Guid?, int)>();
        foreach (var slot in slots.Where(s => s.Day == date.DayOfWeek).OrderBy(s => s.StartTime))
        {
            var slotStart = date.ToDateTime(slot.StartTime);
            var slotEnd = date.ToDateTime(slot.EndTime);
            var held = list
                .Where(l => l.Courses.Contains(slot.CourseId) && !used.Contains((l.Id, slot.CourseId)))
                .Select(l => (l.Id, Local: AcademyClock.ToLocal(l.StartAtUtc)))
                .Where(l => l.Local >= slotStart.AddMinutes(-30) && l.Local < slotEnd)
                .OrderBy(l => Math.Abs((l.Local - slotStart).TotalMinutes))
                .FirstOrDefault();
            if (held.Id == Guid.Empty) { result.Add((slot, null, 0)); continue; }
            used.Add((held.Id, slot.CourseId));
            result.Add((slot, held.Id, (int)Math.Max(0, (held.Local - slotStart).TotalMinutes)));
        }
        return result;
    }

    /// <summary>The courses and subject a teacher is timetabled for right now, to suggest at clock-in.</summary>
    internal static async Task<object?> SuggestionAsync(AcademyDbContext db, Guid facultyId, CancellationToken ct)
    {
        var now = AcademyClock.ToLocal(DateTime.UtcNow);
        var time = TimeOnly.FromDateTime(now);
        var day = now.DayOfWeek;
        var slots = await db.TimetableSlots.AsNoTracking().Where(s => s.FacultyId == facultyId && s.Day == day).ToListAsync(ct);
        var current = slots.Where(s => time >= s.StartTime.AddMinutes(-20) && time < s.EndTime)
            .OrderBy(s => Math.Abs((s.StartTime.ToTimeSpan() - time.ToTimeSpan()).TotalMinutes)).ToList();
        if (current.Count == 0) return null;
        var first = current[0];
        var together = current.Where(s => s.StartTime == first.StartTime && s.SubjectId == first.SubjectId).ToList();
        return new { courseIds = together.Select(s => s.CourseId).Distinct(), subjectId = first.SubjectId, startTime = Hm(first.StartTime), endTime = Hm(first.EndTime) };
    }

    // ---- Syllabus ----

    /// <summary>
    /// A course's syllabus: each subject it teaches with its chapters and which are done. A chapter is done when it was
    /// marked done or a lecture covered it.
    /// </summary>
    internal static async Task<List<object>> SyllabusAsync(AcademyDbContext db, Guid courseId, CancellationToken ct)
    {
        var chapters = await db.SyllabusChapters.AsNoTracking().Where(c => c.CourseId == courseId)
            .OrderBy(c => c.Position).ThenBy(c => c.CreatedAtUtc)
            .Select(c => new
            {
                c.Id, c.SubjectId, c.Title, c.Position, c.DoneOn,
                Lectures = db.LectureChapters.Where(l => l.ChapterId == c.Id)
                    .Join(db.Lectures, l => l.LectureId, x => x.Id, (l, x) => x.Date).ToList()
            })
            .ToListAsync(ct);
        var courseSubjects = await db.CourseSubjects.AsNoTracking().Where(l => l.CourseId == courseId && l.Subject.Active)
            .Select(l => l.SubjectId).ToListAsync(ct);
        var subjectIds = courseSubjects.Union(chapters.Select(c => c.SubjectId)).ToList();
        var names = await db.Subjects.AsNoTracking().Where(s => subjectIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return subjectIds.Where(names.ContainsKey).OrderBy(id => names[id]).Select(id =>
        {
            var own = chapters.Where(c => c.SubjectId == id).Select(c => new
            {
                id = c.Id, title = c.Title, doneOn = c.DoneOn,
                taughtOn = c.Lectures.OrderBy(d => d).ToList(),
                done = c.DoneOn != null || c.Lectures.Count > 0
            }).ToList();
            return (object)new
            {
                subjectId = id, subjectName = names[id], total = own.Count, done = own.Count(c => c.done),
                percent = own.Count == 0 ? (decimal?)null : Math.Round(100m * own.Count(c => c.done) / own.Count, 0),
                chapters = own
            };
        }).ToList();
    }

    private static async Task<IResult> Syllabus(Guid? courseId, AcademyDbContext db, CancellationToken ct)
    {
        var courses = await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name)
            .Select(c => new
            {
                c.Id, c.Name,
                Total = db.SyllabusChapters.Count(x => x.CourseId == c.Id),
                Done = db.SyllabusChapters.Count(x => x.CourseId == c.Id && (x.DoneOn != null || db.LectureChapters.Any(l => l.ChapterId == x.Id)))
            })
            .ToListAsync(ct);
        var picked = courseId is { } id && courses.Any(c => c.Id == id) ? id : courses.FirstOrDefault()?.Id;
        return Results.Ok(new
        {
            courses,
            courseId = picked,
            subjects = picked is { } p ? await SyllabusAsync(db, p, ct) : [],
            allSubjects = await db.Subjects.AsNoTracking().Where(s => s.Active).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct)
        });
    }

    private static async Task<IResult> AddChapters(ChaptersRequest request, AcademyDbContext db, CancellationToken ct)
    {
        if (!await db.Courses.AnyAsync(c => c.Id == request.CourseId, ct)) return ApiResults.Bad("Pick a course.");
        if (!await db.Subjects.AnyAsync(s => s.Id == request.SubjectId, ct)) return ApiResults.Bad("Pick a subject.");
        var titles = (request.Titles ?? []).Select(t => Validate.Text(t, 200)).Where(t => t.Length > 0).ToList();
        if (titles.Count == 0) return ApiResults.Bad("Enter at least one chapter, one per line.");
        var existing = db.SyllabusChapters.Where(c => c.CourseId == request.CourseId && c.SubjectId == request.SubjectId);
        if (await existing.CountAsync(ct) + titles.Count > 200) return ApiResults.Bad("A subject can have at most 200 chapters.");
        var next = (await existing.MaxAsync(c => (int?)c.Position, ct) ?? 0) + 1;
        foreach (var title in titles)
            db.SyllabusChapters.Add(new SyllabusChapter { CourseId = request.CourseId, SubjectId = request.SubjectId, Title = title, Position = next++ });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { added = titles.Count });
    }

    private static async Task<IResult> UpdateChapter(Guid id, ChapterRequest request, AcademyDbContext db, CancellationToken ct)
    {
        var chapter = await db.SyllabusChapters.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chapter is null) return Results.NotFound();
        var title = Validate.Text(request.Title, 200);
        if (title.Length == 0) return ApiResults.Bad("Enter the chapter name.");
        chapter.Title = title;
        chapter.DoneOn = request.Done ? chapter.DoneOn ?? AcademyClock.LocalDate(DateTime.UtcNow) : null;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { chapter.Id });
    }

    private static async Task<IResult> MoveChapter(Guid id, bool up, AcademyDbContext db, CancellationToken ct)
    {
        var chapter = await db.SyllabusChapters.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chapter is null) return Results.NotFound();
        var siblings = await db.SyllabusChapters.Where(c => c.CourseId == chapter.CourseId && c.SubjectId == chapter.SubjectId)
            .OrderBy(c => c.Position).ThenBy(c => c.CreatedAtUtc).ToListAsync(ct);
        var index = siblings.FindIndex(c => c.Id == id);
        var other = index + (up ? -1 : 1);
        if (other < 0 || other >= siblings.Count) return Results.Ok(new { moved = false });
        (siblings[index], siblings[other]) = (siblings[other], siblings[index]);
        for (var i = 0; i < siblings.Count; i++) siblings[i].Position = i + 1;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { moved = true });
    }

    private static async Task<IResult> DeleteChapter(Guid id, AcademyDbContext db, CancellationToken ct)
    {
        var chapter = await db.SyllabusChapters.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chapter is null) return Results.NotFound();
        db.SyllabusChapters.Remove(chapter);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    // ---- Holidays ----

    private static async Task<IResult> Holidays(AcademyDbContext db, CancellationToken ct)
    {
        var from = AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-400);
        return Results.Ok(await db.Holidays.AsNoTracking().Where(h => h.Date >= from).OrderBy(h => h.Date)
            .Select(h => new { h.Id, h.Date, h.Name }).ToListAsync(ct));
    }

    private static async Task<IResult> AddHoliday(HolidayRequest request, AcademyDbContext db, CancellationToken ct)
    {
        if (request.Date is not { } date) return ApiResults.Bad("Choose the date.");
        var name = Validate.Text(request.Name, 120);
        if (name.Length == 0) return ApiResults.Bad("Enter the holiday's name, e.g. Diwali.");
        if (await db.Holidays.AnyAsync(h => h.Date == date, ct)) return ApiResults.Conflict("That day is already a holiday.");
        var holiday = new Holiday { Date = date, Name = name };
        db.Holidays.Add(holiday);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { holiday.Id });
    }

    private static async Task<IResult> DeleteHoliday(Guid id, AcademyDbContext db, CancellationToken ct)
    {
        var holiday = await db.Holidays.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (holiday is null) return Results.NotFound();
        db.Holidays.Remove(holiday);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    // ---- Leave ----

    private static IResult? CheckDates(DateOnly? from, DateOnly? to, string? reason, bool office, out string text)
    {
        text = Validate.Text(reason, 500);
        if (from is not { } f || to is not { } t) return ApiResults.Bad("Choose the first and last day of the leave.");
        if (t < f) return ApiResults.Bad("The last day cannot be before the first day.");
        if (t.DayNumber - f.DayNumber > 60) return ApiResults.Bad("A leave can be at most 61 days; split a longer one.");
        if (!office && f < AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-7)) return ApiResults.Bad("Leave more than a week ago is entered by the office.");
        if (text.Length < 3) return ApiResults.Bad("Give the reason for the leave.");
        return null;
    }

    private static object LeaveJson(StudentLeave l, string name, string course) => new
    {
        id = l.Id, studentId = l.StudentId, studentName = name, course, fromDate = l.FromDate, toDate = l.ToDate,
        days = l.ToDate.DayNumber - l.FromDate.DayNumber + 1, reason = l.Reason, status = l.Status.ToString(), requestedAtUtc = l.CreatedAtUtc
    };

    private static async Task<IResult> Leaves(string? status, AcademyDbContext db, CancellationToken ct)
    {
        var since = AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-90);
        var query = db.StudentLeaves.AsNoTracking().Where(l => l.ToDate >= since || l.Status == LeaveStatus.Pending);
        if (Enum.TryParse<LeaveStatus>(status, true, out var s)) query = query.Where(l => l.Status == s);
        var rows = await query.OrderBy(l => l.Status).ThenByDescending(l => l.FromDate).Take(300)
            .Select(l => new { Leave = l, Name = db.Students.Where(x => x.Id == l.StudentId).Select(x => x.FullName).FirstOrDefault() ?? "",
                               Course = db.Students.Where(x => x.Id == l.StudentId).Select(x => x.Course.Name).FirstOrDefault() ?? "" })
            .ToListAsync(ct);
        var students = await db.Students.AsNoTracking().Where(x => x.Active).OrderBy(x => x.FullName)
            .Select(x => new { x.Id, Name = x.FullName, Course = x.Course.Name }).ToListAsync(ct);
        return Results.Ok(new { leaves = rows.Select(r => LeaveJson(r.Leave, r.Name, r.Course)), students });
    }

    /// <summary>Approved leave turns absences already marked on those days into excused, and back again when withdrawn.</summary>
    private static Task Excuse(AcademyDbContext db, StudentLeave leave, bool excused, CancellationToken ct)
    {
        var lectures = db.Lectures.Where(l => l.Date >= leave.FromDate && l.Date <= leave.ToDate).Select(l => l.Id);
        var (from, to) = excused ? (AttendanceMark.Absent, AttendanceMark.Excused) : (AttendanceMark.Excused, AttendanceMark.Absent);
        return db.LectureAttendances.Where(a => a.StudentId == leave.StudentId && a.Mark == from && lectures.Contains(a.LectureId))
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Mark, to), ct);
    }

    private static async Task<IResult> AddLeave(LeaveRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (CheckDates(request.FromDate, request.ToDate, request.Reason, office: true, out var reason) is { } bad) return bad;
        if (!await db.Students.AnyAsync(s => s.Id == request.StudentId, ct)) return ApiResults.Bad("Pick a student.");
        var leave = new StudentLeave
        {
            StudentId = request.StudentId, FromDate = request.FromDate!.Value, ToDate = request.ToDate!.Value, Reason = reason,
            Status = LeaveStatus.Approved, DecidedByUserId = user.UserId, DecidedAtUtc = DateTime.UtcNow
        };
        db.StudentLeaves.Add(leave);
        await db.SaveChangesAsync(ct);
        await Excuse(db, leave, true, ct);
        return Results.Ok(new { leave.Id });
    }

    private static string LeaveDays(StudentLeave leave) => leave.FromDate == leave.ToDate
        ? leave.FromDate.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)
        : $"{leave.FromDate.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)} to {leave.ToDate.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}";

    private static async Task<IResult> Decide(Guid id, DecideRequest request, AcademyDbContext db, ICurrentUser user, Notifier notifier, CancellationToken ct)
    {
        var leave = await db.StudentLeaves.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (leave is null) return Results.NotFound();
        if (leave.Status != LeaveStatus.Pending) return ApiResults.Conflict("This leave was already decided.");
        leave.Status = request.Approve ? LeaveStatus.Approved : LeaveStatus.Rejected;
        leave.DecidedByUserId = user.UserId;
        leave.DecidedAtUtc = DateTime.UtcNow;
        var name = await db.Students.Where(s => s.Id == leave.StudentId).Select(s => s.FullName).FirstAsync(ct);
        notifier.Send(await notifier.StudentAndParentsAsync(leave.StudentId, ct), "Leave", request.Approve ? "Leave approved" : "Leave not approved",
            $"{name}'s leave ({LeaveDays(leave)}) was {(request.Approve ? "approved" : "not approved")}.", "/student");
        await db.SaveChangesAsync(ct);
        if (request.Approve) await Excuse(db, leave, true, ct);
        return Results.Ok(new { status = leave.Status.ToString() });
    }

    private static async Task<IResult> DeleteLeave(Guid id, AcademyDbContext db, CancellationToken ct)
    {
        var leave = await db.StudentLeaves.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (leave is null) return Results.NotFound();
        if (leave.Status == LeaveStatus.Approved) await Excuse(db, leave, false, ct);
        db.StudentLeaves.Remove(leave);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>Students on approved leave on a date, among these students.</summary>
    internal static async Task<HashSet<Guid>> OnLeaveAsync(AcademyDbContext db, DateOnly date, ICollection<Guid> studentIds, CancellationToken ct) =>
        (await db.StudentLeaves.AsNoTracking()
            .Where(l => l.Status == LeaveStatus.Approved && l.FromDate <= date && l.ToDate >= date && studentIds.Contains(l.StudentId))
            .Select(l => l.StudentId).ToListAsync(ct)).ToHashSet();

    private static Task<Guid?> OwnStudentAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct) =>
        db.Users.Where(u => u.Id == user.UserId).Select(u => u.StudentId).FirstOrDefaultAsync(ct);

    private static async Task<IResult> OwnLeaves(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await OwnStudentAsync(db, user, ct) is not { } studentId) return ApiResults.Error(StatusCodes.Status403Forbidden, "This login is not linked to a student record.");
        var rows = await db.StudentLeaves.AsNoTracking().Where(l => l.StudentId == studentId).OrderByDescending(l => l.FromDate).Take(50).ToListAsync(ct);
        return Results.Ok(rows.Select(l => LeaveJson(l, "", "")));
    }

    private static async Task<IResult> RequestLeave(OwnLeaveRequest request, AcademyDbContext db, ICurrentUser user, Notifier notifier, CancellationToken ct)
    {
        if (await OwnStudentAsync(db, user, ct) is not { } studentId) return ApiResults.Error(StatusCodes.Status403Forbidden, "This login is not linked to a student record.");
        if (CheckDates(request.FromDate, request.ToDate, request.Reason, office: false, out var reason) is { } bad) return bad;
        if (await db.StudentLeaves.CountAsync(l => l.StudentId == studentId && l.Status == LeaveStatus.Pending, ct) >= 5)
            return ApiResults.Bad("You already have 5 leave requests waiting. Ask the office to decide them first.");
        var leave = new StudentLeave { StudentId = studentId, FromDate = request.FromDate!.Value, ToDate = request.ToDate!.Value, Reason = reason, Status = LeaveStatus.Pending };
        db.StudentLeaves.Add(leave);
        var name = await db.Students.Where(s => s.Id == studentId).Select(s => s.FullName).FirstAsync(ct);
        notifier.Send(await notifier.OfficeAsync(Permissions.LecturesManage, ct), "Leave", $"Leave request: {name}",
            $"{LeaveDays(leave)}. {reason}", "/app/lectures/leave");
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { leave.Id, status = leave.Status.ToString() });
    }
}
