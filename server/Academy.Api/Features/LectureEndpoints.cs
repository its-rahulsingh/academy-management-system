using Academy.Api.Infrastructure.Push;
using System.Globalization;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// Lectures: every class held, who taught it to which courses, what was covered, the presentation used and who
/// attended. A faculty member's clock-in starts a lecture (see <see cref="AttendanceEndpoints"/>); Super Admins,
/// Admins and Staff can also record one from the office. The roll can be taken by the lecture's own teacher (within
/// a week) or by the office (any time). The day view puts a whole day in one place.
/// </summary>
public static class LectureEndpoints
{
    /// <summary>How long a teacher can still take or correct the roll of their own lecture.</summary>
    public const int TeacherRollDays = 7;

    public sealed record LectureRequest(
        DateOnly? Date, string? StartTime, string? EndTime, Guid? FacultyId, Guid? SubjectId, List<Guid>? CourseIds, string? Topic,
        string? Homework = null, List<Guid>? ChapterIds = null);
    public sealed record MarkRequest(Guid StudentId, AttendanceMark Mark);
    public sealed record RollRequest(List<MarkRequest>? Marks);
    public sealed record ShownRequest(int Slide, int Total);

    /// <summary>Days absent in a row that the day view calls out.</summary>
    public const int AbsentStreakDays = 3;

    public static void MapLectureEndpoints(this RouteGroupBuilder academy)
    {
        var group = academy.MapGroup("/lectures");
        group.MapGet("", Day).RequirePermission(Permissions.LecturesManage);
        group.MapGet("/excel", Download).RequirePermission(Permissions.LecturesManage);
        group.MapPost("", Record).RequirePermission(Permissions.LecturesManage);
        group.MapDelete("/{id:guid}", Delete).RequirePermission(Permissions.LecturesManage);
        // Open to the office and to the lecture's own teacher; checked per lecture.
        group.MapGet("/options", Options);
        group.MapGet("/mine", Mine).RequirePermission(Permissions.FacultyPortal);
        group.MapPut("/{id:guid}", Update);
        group.MapGet("/{id:guid}/roll", Roll);
        group.MapPut("/{id:guid}/roll", SaveRoll);
        group.MapGet("/{id:guid}/chapters", Chapters);
        academy.MapPost("/teaching/decks/{id:guid}/shown", Shown).RequirePermission(Permissions.TeachingStudio);
    }

    // ---- Who may touch a lecture ----

    private static IResult NotTeacher() =>
        ApiResults.Error(StatusCodes.Status403Forbidden, "This login is not linked to a faculty record. Ask the academy to check it.");

    private static bool IsOffice(ICurrentUser user) => RolePermissions.Has(user.Role, Permissions.LecturesManage);

    private static async Task<Guid?> OwnFacultyIdAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct) =>
        RolePermissions.Has(user.Role, Permissions.FacultyPortal)
            ? await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FacultyId).FirstOrDefaultAsync(ct)
            : null;

    /// <summary>The lecture, if the office is asking, or the teacher who taught it within the last week.</summary>
    private static async Task<(Lecture? Lecture, IResult? Error)> AccessibleAsync(AcademyDbContext db, ICurrentUser user, Guid id, bool tracked, CancellationToken ct)
    {
        var query = tracked ? db.Lectures : db.Lectures.AsNoTracking();
        var lecture = await query.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lecture is null) return (null, Results.NotFound());
        if (IsOffice(user)) return (lecture, null);
        if (!RolePermissions.Has(user.Role, Permissions.FacultyPortal)) return (null, NotTeacher());
        var facultyId = await OwnFacultyIdAsync(db, user, ct);
        if (facultyId is null || lecture.FacultyId != facultyId) return (null, Results.NotFound());
        if (lecture.Date < AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-TeacherRollDays))
            return (null, ApiResults.Bad($"Lectures older than {TeacherRollDays} days can only be changed by the office."));
        return (lecture, null);
    }

    // ---- Courses and students ----

    /// <summary>Checks the chosen courses are this academy's active courses; returns them without repeats.</summary>
    internal static async Task<(List<Guid>? Ids, IResult? Error)> CheckCoursesAsync(AcademyDbContext db, List<Guid>? courseIds, CancellationToken ct)
    {
        var ids = (courseIds ?? []).Distinct().ToList();
        if (ids.Count > 20) return (null, ApiResults.Bad("Pick at most 20 courses for one lecture."));
        if (ids.Count > 0 && await db.Courses.CountAsync(c => ids.Contains(c.Id) && c.Active, ct) != ids.Count)
            return (null, ApiResults.Bad("Pick courses from the list."));
        return (ids, null);
    }

    internal static void SetCourses(AcademyDbContext db, Guid lectureId, IEnumerable<LectureCourse> existing, List<Guid> wanted)
    {
        db.LectureCourses.RemoveRange(existing.Where(c => !wanted.Contains(c.CourseId)));
        foreach (var courseId in wanted.Where(w => existing.All(c => c.CourseId != w)))
            db.LectureCourses.Add(new LectureCourse { LectureId = lectureId, CourseId = courseId });
    }

    /// <summary>The academic year a date falls in, if any.</summary>
    private static Task<Guid?> YearOnAsync(AcademyDbContext db, DateOnly date, CancellationToken ct) =>
        db.AcademicYears.Where(y => y.StartDate <= date && y.EndDate >= date).Select(y => (Guid?)y.Id).FirstOrDefaultAsync(ct);

    /// <summary>Active students of these courses in the academic year of the date: who is expected at the lecture.</summary>
    private static async Task<List<(Guid Id, string Name, Guid CourseId)>> ExpectedAsync(AcademyDbContext db, DateOnly date, ICollection<Guid> courseIds, CancellationToken ct)
    {
        if (courseIds.Count == 0) return [];
        var year = await YearOnAsync(db, date, ct);
        var rows = await db.Students.AsNoTracking()
            .Where(s => s.Active && courseIds.Contains(s.CourseId) && (year == null || s.AcademicYearId == year))
            .OrderBy(s => s.FullName)
            .Select(s => new { s.Id, s.FullName, s.CourseId })
            .ToListAsync(ct);
        return rows.Select(r => (r.Id, r.FullName, r.CourseId)).ToList();
    }

    // ---- Options for the forms ----

    private static async Task<IResult> Options(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var office = IsOffice(user);
        var own = await OwnFacultyIdAsync(db, user, ct);
        if (!office && own is null) return NotTeacher();
        var courses = await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var subjects = await db.Subjects.AsNoTracking().Where(s => s.Active).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var faculty = office
            ? await db.Faculty.AsNoTracking().Where(f => f.Active).OrderBy(f => f.FullName).Select(f => new { f.Id, Name = f.FullName }).ToListAsync(ct)
            : [];
        var suggested = own is { } facultyId ? await ClassPlanningEndpoints.SuggestionAsync(db, facultyId, ct) : null;
        return Results.Ok(new { courses, subjects, faculty, suggested });
    }

    // ---- The day view ----

    private sealed record Row(
        Guid Id, DateOnly Date, DateTime StartAtUtc, DateTime? EndAtUtc, string Status, string? FacultyName, string? SubjectName,
        List<(Guid Id, string Name)> Courses, string Topic, bool ByOffice, string? Review, string? InMethod, string? OutMethod,
        Guid? DeckId, Guid? TeachingSessionId, string? DeckTitle, int InkSlides, int SlidesShown, int SlideCount, bool RollTaken,
        int Present, int Late, int Absent, int Excused, int Expected, List<string> Absentees, List<string> LateNames,
        string Homework, List<string> Chapters);

    private static DateOnly ParseDate(string? date) =>
        DateOnly.TryParseExact(date ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : AcademyClock.LocalDate(DateTime.UtcNow);

    private static async Task<List<Row>> LoadDayAsync(AcademyDbContext db, DateOnly date, CancellationToken ct)
    {
        var lectures = await db.Lectures.AsNoTracking().Where(l => l.Date == date).OrderBy(l => l.StartAtUtc)
            .Select(l => new
            {
                l.Id, l.Date, l.StartAtUtc, l.EndAtUtc, l.Topic, l.ClockId, l.TeachingSessionId, l.RollTakenAtUtc, l.Homework,
                Chapters = db.LectureChapters.Where(c => c.LectureId == l.Id)
                    .Join(db.SyllabusChapters, c => c.ChapterId, x => x.Id, (c, x) => x.Title).ToList(),
                FacultyName = db.Faculty.Where(f => f.Id == l.FacultyId).Select(f => f.FullName).FirstOrDefault(),
                SubjectName = db.Subjects.Where(s => s.Id == l.SubjectId).Select(s => s.Name).FirstOrDefault(),
                Clock = db.FacultyClocks.Where(c => c.Id == l.ClockId)
                    .Select(c => new { c.OutAtUtc, c.InMethod, c.OutMethod, c.SessionId }).FirstOrDefault(),
                l.SlidesShown, l.SlideCount,
                DeckId = l.DeckId ?? db.TeachingSessions.Where(s => s.Id == l.TeachingSessionId).Select(s => (Guid?)s.DeckId).FirstOrDefault(),
                InkSlides = db.TeachingSessions.Where(s => s.Id == l.TeachingSessionId).Select(s => s.InkSlides).FirstOrDefault(),
                DeckTitle = db.TeachingDecks
                    .Where(d => d.Id == (l.DeckId ?? db.TeachingSessions.Where(s => s.Id == l.TeachingSessionId).Select(s => (Guid?)s.DeckId).FirstOrDefault()))
                    .Select(d => d.Title).FirstOrDefault()
            })
            .ToListAsync(ct);
        if (lectures.Count == 0) return [];

        var ids = lectures.Select(l => l.Id).ToList();
        var links = await db.LectureCourses.AsNoTracking().Where(c => ids.Contains(c.LectureId))
            .Select(c => new { c.LectureId, c.CourseId, Name = db.Courses.Where(x => x.Id == c.CourseId).Select(x => x.Name).FirstOrDefault() ?? "" })
            .ToListAsync(ct);
        var marks = await db.LectureAttendances.AsNoTracking().Where(a => ids.Contains(a.LectureId))
            .Select(a => new { a.LectureId, a.Mark, Name = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.FullName).FirstOrDefault() ?? "" })
            .ToListAsync(ct);
        var sessionIds = lectures.Where(l => l.Clock?.SessionId != null).Select(l => l.Clock!.SessionId!.Value).ToList();
        var reviews = await db.FacultySessions.AsNoTracking().Where(s => sessionIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Review, s.Status }).ToDictionaryAsync(s => s.Id, ct);
        var expected = (await ExpectedAsync(db, date, links.Select(c => c.CourseId).Distinct().ToList(), ct))
            .GroupBy(s => s.CourseId).ToDictionary(g => g.Key, g => g.Count());

        return lectures.Select(l =>
        {
            var courses = links.Where(c => c.LectureId == l.Id).OrderBy(c => c.Name).Select(c => (c.CourseId, c.Name)).ToList();
            var own = marks.Where(m => m.LectureId == l.Id).ToList();
            var taken = l.RollTakenAtUtc != null;
            var status = l.EndAtUtc != null ? "Done"
                : l.Clock is { OutAtUtc: not null } ? "NeedsEndTime"
                : "Running";
            string? review = null;
            if (l.Clock?.SessionId is { } sid && reviews.TryGetValue(sid, out var r))
                review = r.Status == LedgerStatus.Voided ? "Voided" : r.Review.ToString();
            return new Row(
                l.Id, l.Date, l.StartAtUtc, l.EndAtUtc, status, l.FacultyName, l.SubjectName, courses, l.Topic, l.ClockId == null, review,
                l.Clock?.InMethod.ToString(), l.Clock?.OutMethod?.ToString(),
                l.DeckId, l.TeachingSessionId, l.DeckTitle, l.InkSlides, l.SlidesShown, l.SlideCount, taken,
                own.Count(m => m.Mark == AttendanceMark.Present), own.Count(m => m.Mark == AttendanceMark.Late),
                own.Count(m => m.Mark == AttendanceMark.Absent), own.Count(m => m.Mark == AttendanceMark.Excused),
                taken ? own.Count : courses.Sum(c => expected.GetValueOrDefault(c.CourseId)),
                own.Where(m => m.Mark == AttendanceMark.Absent).Select(m => m.Name).OrderBy(n => n).ToList(),
                own.Where(m => m.Mark == AttendanceMark.Late).Select(m => m.Name).OrderBy(n => n).ToList(),
                l.Homework, l.Chapters);
        }).ToList();
    }

    private static string Clock(DateTime utc) => AcademyClock.ToLocal(utc).ToString("h:mm tt", CultureInfo.InvariantCulture).ToLowerInvariant();

    private static async Task<IResult> Day(string? date, AcademyDbContext db, CancellationToken ct)
    {
        var day = ParseDate(date);
        var now = DateTime.UtcNow;
        var rows = await LoadDayAsync(db, day, ct);

        // Students marked absent in any lecture of the day, with which lectures they missed.
        var ids = rows.Select(r => r.Id).ToList();
        var absences = await db.LectureAttendances.AsNoTracking()
            .Where(a => ids.Contains(a.LectureId) && a.Mark == AttendanceMark.Absent)
            .Select(a => new
            {
                a.StudentId, a.LectureId,
                Name = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.FullName).FirstOrDefault() ?? "",
                Course = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.Course.Name).FirstOrDefault() ?? ""
            })
            .ToListAsync(ct);
        var absent = absences.GroupBy(a => a.StudentId).Select(g =>
        {
            var first = g.First();
            var missed = g.Select(a => rows.First(r => r.Id == a.LectureId)).OrderBy(r => r.StartAtUtc)
                .Select(r => $"{Clock(r.StartAtUtc)} {r.SubjectName ?? "class"}").ToList();
            return new { studentId = g.Key, name = first.Name, course = first.Course, missed };
        }).OrderBy(a => a.name).ToList();

        // Courses with students this year but no lecture on the day.
        var year = await YearOnAsync(db, day, ct);
        var taught = rows.SelectMany(r => r.Courses.Select(c => c.Id)).ToHashSet();
        var idle = await db.Courses.AsNoTracking().Where(c => c.Active)
            .Select(c => new { c.Id, c.Name, Students = db.Students.Count(s => s.CourseId == c.Id && s.Active && (year == null || s.AcademicYearId == year)) })
            .ToListAsync(ct);

        var streaks = await AbsentStreaksAsync(db, day, ct);

        // The timetable against what was held. A slot is missed once it started more than 15 minutes ago with no lecture.
        var holiday = await db.Holidays.AsNoTracking().Where(h => h.Date == day).Select(h => h.Name).FirstOrDefaultAsync(ct);
        var matched = holiday is null
            ? ClassPlanningEndpoints.MatchSlots(await ClassPlanningEndpoints.SlotsAsync(db, ct),
                rows.Select(r => (r.Id, r.StartAtUtc, (IReadOnlyCollection<Guid>)r.Courses.Select(c => c.Id).ToList())), day)
            : [];
        var localNow = AcademyClock.ToLocal(now);
        var missed = matched.Where(m => m.LectureId is null && day.ToDateTime(m.Slot.StartTime).AddMinutes(15) < localNow)
            .Select(m => ClassPlanningEndpoints.SlotJson(m.Slot)).ToList();
        var lateness = matched.Where(m => m.LectureId is not null).GroupBy(m => m.LectureId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var taken = rows.Where(r => r.RollTaken).ToList();
        var marked = taken.Sum(r => r.Present + r.Late + r.Absent);
        return Results.Ok(new
        {
            date = day,
            serverNowUtc = now,
            summary = new
            {
                lectures = rows.Count,
                running = rows.Count(r => r.Status == "Running"),
                minutes = rows.Sum(r => (int)Math.Max(0, ((r.EndAtUtc ?? (r.Status == "Running" ? now : r.StartAtUtc)) - r.StartAtUtc).TotalMinutes)),
                rollsTaken = taken.Count,
                rollsMissing = rows.Count(r => !r.RollTaken && r.Courses.Count > 0),
                present = taken.Sum(r => r.Present),
                late = taken.Sum(r => r.Late),
                absent = taken.Sum(r => r.Absent),
                attendancePercent = marked == 0 ? (decimal?)null : Math.Round(100m * taken.Sum(r => r.Present + r.Late) / marked, 1),
                absentStudents = absent.Count,
                planned = matched.Count,
                missed = missed.Count
            },
            holiday,
            missedSlots = missed,
            lectures = rows.Select(r => new
            {
                r.Id, r.StartAtUtc, r.EndAtUtc, r.Status, r.FacultyName, r.SubjectName,
                courses = r.Courses.Select(c => new { id = c.Id, name = c.Name }), r.Topic, r.ByOffice, r.Review, r.InMethod, r.OutMethod,
                deck = r.DeckId is null ? null : new
                {
                    deckId = r.DeckId, sessionId = r.TeachingSessionId, title = r.DeckTitle, inkSlides = r.InkSlides,
                    slidesShown = r.SlidesShown, slideCount = r.SlideCount
                },
                r.RollTaken, r.Present, r.Late, r.Absent, r.Excused, r.Expected, r.Absentees, r.LateNames, r.Homework, r.Chapters,
                slot = lateness.TryGetValue(r.Id, out var m)
                    ? new { startTime = ClassPlanningEndpoints.Hm(m.Slot.StartTime), endTime = ClassPlanningEndpoints.Hm(m.Slot.EndTime), lateMinutes = m.LateMinutes }
                    : null
            }),
            absentStudents = absent,
            absentStreaks = streaks,
            coursesWithoutLecture = idle.Where(c => holiday == null && c.Students > 0 && !taught.Contains(c.Id)).OrderBy(c => c.Name)
                .Select(c => new { c.Id, c.Name, c.Students })
        });
    }

    private static async Task<IResult> Download(string? date, AcademyDbContext db, CancellationToken ct)
    {
        var day = ParseDate(date);
        var rows = await LoadDayAsync(db, day, ct);
        using var book = new XLWorkbook();
        Excel.Sheet(book, "Lectures",
            ["Date", "Start", "End", "Minutes", "Faculty", "Subject", "Courses", "What was taught", "Presentation", "Recorded by",
             "Roll taken", "Present", "Late", "Absent", "Students", "Absent students"],
            rows.Select(r => new object?[]
            {
                r.Date, Clock(r.StartAtUtc), r.EndAtUtc is { } e ? Clock(e) : r.Status == "Running" ? "Running" : "Not clocked out",
                r.EndAtUtc is { } end ? (int)(end - r.StartAtUtc).TotalMinutes : null,
                r.FacultyName ?? "", r.SubjectName ?? "", string.Join(", ", r.Courses.Select(c => c.Name)), r.Topic,
                r.DeckTitle is null ? "" : r.SlideCount > 0 ? $"{r.DeckTitle} (slides 1–{r.SlidesShown} of {r.SlideCount})" : r.DeckTitle,
                r.ByOffice ? "Office" : "Clock-in", r.RollTaken ? "Yes" : "No", r.Present, r.Late, r.Absent, r.Expected, string.Join(", ", r.Absentees)
            }));

        var ids = rows.Select(r => r.Id).ToList();
        var marks = await db.LectureAttendances.AsNoTracking().Where(a => ids.Contains(a.LectureId))
            .Select(a => new
            {
                a.LectureId, a.Mark,
                Name = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.FullName).FirstOrDefault() ?? "",
                Course = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.Course.Name).FirstOrDefault() ?? ""
            })
            .ToListAsync(ct);
        Excel.Sheet(book, "Attendance", ["Start", "Subject", "Faculty", "Student", "Course", "Attendance"],
            marks.Select(m => (Mark: m, Lecture: rows.First(r => r.Id == m.LectureId)))
                .OrderBy(x => x.Lecture.StartAtUtc).ThenBy(x => x.Mark.Name)
                .Select(x => new object?[] { Clock(x.Lecture.StartAtUtc), x.Lecture.SubjectName ?? "", x.Lecture.FacultyName ?? "", x.Mark.Name, x.Mark.Course, x.Mark.Mark.ToString() }));
        return Excel.File(book, $"lectures-{day:yyyy-MM-dd}.xlsx");
    }

    // ---- A teacher's own lectures ----

    private static async Task<IResult> Mine(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await OwnFacultyIdAsync(db, user, ct) is not { } facultyId) return NotTeacher();
        var since = AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-TeacherRollDays);
        var lectures = await db.Lectures.AsNoTracking().Where(l => l.FacultyId == facultyId && l.Date >= since)
            .OrderByDescending(l => l.StartAtUtc).Take(50)
            .Select(l => new
            {
                l.Id, l.Date, l.StartAtUtc, l.EndAtUtc, l.Topic, rollTaken = l.RollTakenAtUtc != null,
                subjectName = db.Subjects.Where(s => s.Id == l.SubjectId).Select(s => s.Name).FirstOrDefault(),
                courses = db.LectureCourses.Where(c => c.LectureId == l.Id)
                    .Select(c => db.Courses.Where(x => x.Id == c.CourseId).Select(x => x.Name).FirstOrDefault()).ToList(),
                present = db.LectureAttendances.Count(a => a.LectureId == l.Id && (a.Mark == AttendanceMark.Present || a.Mark == AttendanceMark.Late)),
                marked = db.LectureAttendances.Count(a => a.LectureId == l.Id)
            })
            .ToListAsync(ct);
        return Results.Ok(lectures);
    }

    // ---- Recording and editing ----

    private static (DateTime? Start, DateTime? End, IResult? Error) Times(DateOnly? date, string? startTime, string? endTime)
    {
        if (date is not { } d) return (null, null, ApiResults.Bad("Choose the date of the lecture."));
        var today = AcademyClock.LocalDate(DateTime.UtcNow);
        if (d > today) return (null, null, ApiResults.Bad("The date cannot be in the future."));
        if (At(d, startTime) is not { } start || At(d, endTime) is not { } end)
            return (null, null, ApiResults.Bad("Enter when the lecture started and ended, e.g. 10:00 and 11:15."));
        if (end <= start) return (null, null, ApiResults.Bad("The end time must be after the start time."));
        if (end - start > TimeSpan.FromHours(12)) return (null, null, ApiResults.Bad("A lecture cannot be longer than 12 hours."));
        return (start, end, null);
    }

    private static DateTime? At(DateOnly date, string? text) =>
        TimeOnly.TryParseExact((text ?? "").Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? DateTime.SpecifyKind(date.ToDateTime(time) - AcademyClock.Offset, DateTimeKind.Utc)
            : null;

    private static async Task<IResult?> CheckPeopleAsync(AcademyDbContext db, Guid? facultyId, Guid? subjectId, CancellationToken ct)
    {
        if (facultyId is { } f && !await db.Faculty.AnyAsync(x => x.Id == f, ct)) return ApiResults.Bad("Pick a teacher from the list.");
        if (subjectId is { } s && !await db.Subjects.AnyAsync(x => x.Id == s, ct)) return ApiResults.Bad("Pick a subject from the list.");
        return null;
    }

    /// <summary>
    /// The office records a lecture by hand, e.g. for a teacher without a portal login. It is a record of the class
    /// and its attendance only: teaching time and pay still come from clock-ins and the Faculty screen.
    /// </summary>
    private static async Task<IResult> Record(LectureRequest request, AcademyDbContext db, CancellationToken ct)
    {
        var (start, end, error) = Times(request.Date, request.StartTime, request.EndTime);
        if (error is not null) return error;
        if (await CheckPeopleAsync(db, request.FacultyId, request.SubjectId, ct) is { } bad) return bad;
        var (courses, courseError) = await CheckCoursesAsync(db, request.CourseIds, ct);
        if (courseError is not null) return courseError;
        if (courses!.Count == 0) return ApiResults.Bad("Pick the course or courses that attended.");

        var lecture = new Lecture
        {
            Date = request.Date!.Value, StartAtUtc = start!.Value, EndAtUtc = end, FacultyId = request.FacultyId, SubjectId = request.SubjectId,
            Topic = Validate.Text(request.Topic, 200), Homework = Validate.Text(request.Homework, 1000)
        };
        db.Lectures.Add(lecture);
        SetCourses(db, lecture.Id, [], courses);
        await db.SaveChangesAsync(ct);
        if (request.ChapterIds is { } chapters) { await SetChaptersAsync(db, lecture.Id, chapters, ct); await db.SaveChangesAsync(ct); }
        return Results.Ok(new { lecture.Id });
    }

    /// <summary>
    /// Changes the courses, subject and topic. The office can also change the teacher and times of a lecture it
    /// recorded; a clock-in's times come from the clock and are corrected on the Faculty screen.
    /// </summary>
    private static async Task<IResult> Update(Guid id, LectureRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var (lecture, denied) = await AccessibleAsync(db, user, id, tracked: true, ct);
        if (denied is not null) return denied;
        var (courses, courseError) = await CheckCoursesAsync(db, request.CourseIds, ct);
        if (courseError is not null) return courseError;
        if (await CheckPeopleAsync(db, null, request.SubjectId, ct) is { } bad) return bad;

        if (lecture!.ClockId is null && IsOffice(user))
        {
            var (start, end, error) = Times(request.Date ?? lecture.Date, request.StartTime, request.EndTime);
            if (error is not null) return error;
            if (await CheckPeopleAsync(db, request.FacultyId, null, ct) is { } badFaculty) return badFaculty;
            lecture.Date = request.Date ?? lecture.Date;
            lecture.StartAtUtc = start!.Value;
            lecture.EndAtUtc = end;
            lecture.FacultyId = request.FacultyId;
        }
        lecture.SubjectId = request.SubjectId;
        lecture.Topic = Validate.Text(request.Topic, 200);
        if (request.Homework is not null) lecture.Homework = Validate.Text(request.Homework, 1000);
        var existing = await db.LectureCourses.Where(c => c.LectureId == id).ToListAsync(ct);
        SetCourses(db, id, existing, courses!);
        await db.SaveChangesAsync(ct);
        if (request.ChapterIds is { } chapters) { await SetChaptersAsync(db, id, chapters, ct); await db.SaveChangesAsync(ct); }
        return Results.Ok(new { lecture.Id });
    }

    /// <summary>Only lectures the office recorded can be deleted here; a clock-in's lecture goes with its teaching time.</summary>
    private static async Task<IResult> Delete(Guid id, AcademyDbContext db, CancellationToken ct)
    {
        var lecture = await db.Lectures.FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lecture is null) return Results.NotFound();
        if (lecture.ClockId is not null) return ApiResults.Bad("This lecture came from the teacher's clock-in. Reject its teaching time on the Faculty screen instead.");
        db.Lectures.Remove(lecture);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    // ---- The roll ----

    private static async Task<IResult> Roll(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var (lecture, denied) = await AccessibleAsync(db, user, id, tracked: false, ct);
        if (denied is not null) return denied;
        var courses = await db.LectureCourses.AsNoTracking().Where(c => c.LectureId == id)
            .Select(c => new { c.CourseId, Name = db.Courses.Where(x => x.Id == c.CourseId).Select(x => x.Name).FirstOrDefault() ?? "" })
            .ToListAsync(ct);
        var courseNames = courses.ToDictionary(c => c.CourseId, c => c.Name);
        var expected = await ExpectedAsync(db, lecture!.Date, courseNames.Keys, ct);
        var marks = await db.LectureAttendances.AsNoTracking().Where(a => a.LectureId == id)
            .Select(a => new { a.StudentId, a.Mark, Name = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.FullName).FirstOrDefault() ?? "",
                               CourseId = db.Students.Where(s => s.Id == a.StudentId).Select(s => s.CourseId).FirstOrDefault() })
            .ToListAsync(ct);

        // Everyone expected now, plus anyone already marked who has since left or changed course.
        var onLeave = await ClassPlanningEndpoints.OnLeaveAsync(db, lecture.Date, expected.Select(s => s.Id).ToList(), ct);
        var students = expected.Select(s => new { id = s.Id, name = s.Name, course = courseNames.GetValueOrDefault(s.CourseId, ""),
                                                 mark = marks.FirstOrDefault(m => m.StudentId == s.Id)?.Mark, onLeave = onLeave.Contains(s.Id) })
            .Concat(marks.Where(m => expected.All(s => s.Id != m.StudentId))
                .Select(m => new { id = m.StudentId, name = m.Name, course = courseNames.GetValueOrDefault(m.CourseId, ""), mark = (AttendanceMark?)m.Mark, onLeave = false }))
            .OrderBy(s => s.name)
            .ToList();
        return Results.Ok(new
        {
            lecture = new
            {
                lecture.Id, lecture.Date, lecture.StartAtUtc, lecture.EndAtUtc, lecture.Topic, lecture.Homework, lecture.FacultyId, lecture.SubjectId,
                chapterIds = await db.LectureChapters.Where(c => c.LectureId == id).Select(c => c.ChapterId).ToListAsync(ct),
                byOffice = lecture.ClockId == null,
                subjectName = await db.Subjects.Where(s => s.Id == lecture.SubjectId).Select(s => s.Name).FirstOrDefaultAsync(ct),
                facultyName = await db.Faculty.Where(f => f.Id == lecture.FacultyId).Select(f => f.FullName).FirstOrDefaultAsync(ct),
                courses = courses.Select(c => new { id = c.CourseId, name = c.Name }),
                rollTaken = lecture.RollTakenAtUtc != null, lecture.RollTakenAtUtc
            },
            students
        });
    }

    /// <summary>Saves the roll: one mark for every student given. Students not on the list keep no mark.</summary>
    private static async Task<IResult> SaveRoll(Guid id, RollRequest request, AcademyDbContext db, ICurrentUser user, Notifier notifier, CancellationToken ct)
    {
        var (lecture, denied) = await AccessibleAsync(db, user, id, tracked: true, ct);
        if (denied is not null) return denied;
        var wanted = (request.Marks ?? []).GroupBy(m => m.StudentId).Select(g => g.Last()).ToList();
        if (wanted.Count == 0) return ApiResults.Bad("Add the lecture's courses first: there is nobody to mark.");
        if (wanted.Any(m => !Enum.IsDefined(m.Mark))) return ApiResults.Bad("Mark each student present, late, absent or on leave.");

        var courseIds = await db.LectureCourses.Where(c => c.LectureId == id).Select(c => c.CourseId).ToListAsync(ct);
        var allowed = (await ExpectedAsync(db, lecture!.Date, courseIds, ct)).Select(s => s.Id).ToHashSet();
        var existing = await db.LectureAttendances.Where(a => a.LectureId == id).ToListAsync(ct);
        allowed.UnionWith(existing.Select(a => a.StudentId));
        if (wanted.Any(m => !allowed.Contains(m.StudentId))) return ApiResults.Bad("Only students of the lecture's courses can be marked.");

        // A student newly marked absent hears about it (not again when the roll is saved twice).
        var absent = wanted.Where(m => m.Mark == AttendanceMark.Absent && existing.FirstOrDefault(a => a.StudentId == m.StudentId)?.Mark != AttendanceMark.Absent)
            .Select(m => m.StudentId).ToList();
        if (absent.Count > 0)
        {
            var subject = await db.Subjects.Where(s => s.Id == lecture.SubjectId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "class";
            var names = await db.Students.Where(s => absent.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.FullName, ct);
            var to = (await notifier.StudentsAndParentsAsync(absent, ct)).ToLookup(r => r.StudentId);
            foreach (var studentId in absent)
                notifier.Send(to[studentId], "Attendance", $"{names[studentId]} was absent from {subject}",
                    $"Marked absent in the {subject} lecture on {lecture.Date.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}. If this is wrong, please tell the office.", "/student");
        }
        foreach (var m in wanted)
        {
            var row = existing.FirstOrDefault(a => a.StudentId == m.StudentId);
            if (row is null) db.LectureAttendances.Add(new LectureAttendance { LectureId = id, StudentId = m.StudentId, Mark = m.Mark });
            else row.Mark = m.Mark;
        }
        lecture.RollTakenAtUtc = DateTime.UtcNow;
        lecture.RollTakenByUserId = user.UserId;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            present = wanted.Count(m => m.Mark == AttendanceMark.Present),
            late = wanted.Count(m => m.Mark == AttendanceMark.Late),
            absent = wanted.Count(m => m.Mark == AttendanceMark.Absent),
            excused = wanted.Count(m => m.Mark == AttendanceMark.Excused)
        });
    }

    // ---- Chapters covered ----

    /// <summary>The syllabus chapters a lecture can cover: its courses' chapters, of its subject when it has one.</summary>
    private static async Task<List<SyllabusChapter>> ChapterChoicesAsync(AcademyDbContext db, Guid lectureId, Guid? subjectId, CancellationToken ct)
    {
        var courseIds = await db.LectureCourses.Where(c => c.LectureId == lectureId).Select(c => c.CourseId).ToListAsync(ct);
        return await db.SyllabusChapters.AsNoTracking()
            .Where(c => courseIds.Contains(c.CourseId) && (subjectId == null || c.SubjectId == subjectId))
            .OrderBy(c => c.SubjectId).ThenBy(c => c.Position).ToListAsync(ct);
    }

    private static async Task SetChaptersAsync(AcademyDbContext db, Guid lectureId, List<Guid> chapterIds, CancellationToken ct)
    {
        var subjectId = await db.Lectures.Where(l => l.Id == lectureId).Select(l => l.SubjectId).FirstOrDefaultAsync(ct);
        var allowed = (await ChapterChoicesAsync(db, lectureId, subjectId, ct)).Select(c => c.Id).ToHashSet();
        var wanted = chapterIds.Where(allowed.Contains).Distinct().ToList();
        var existing = await db.LectureChapters.Where(c => c.LectureId == lectureId).ToListAsync(ct);
        db.LectureChapters.RemoveRange(existing.Where(c => !wanted.Contains(c.ChapterId)));
        foreach (var id in wanted.Where(w => existing.All(c => c.ChapterId != w)))
            db.LectureChapters.Add(new LectureChapter { LectureId = lectureId, ChapterId = id });
    }

    private static async Task<IResult> Chapters(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var (lecture, denied) = await AccessibleAsync(db, user, id, tracked: false, ct);
        if (denied is not null) return denied;
        var choices = await ChapterChoicesAsync(db, id, lecture!.SubjectId, ct);
        var ids = choices.Select(c => c.Id).ToList();
        var covered = await db.LectureChapters.AsNoTracking().Where(c => ids.Contains(c.ChapterId))
            .Select(c => new { c.ChapterId, c.LectureId }).ToListAsync(ct);
        var subjectIds = choices.Select(c => c.SubjectId).Distinct().ToList();
        var courseIds = choices.Select(c => c.CourseId).Distinct().ToList();
        var subjects = await db.Subjects.AsNoTracking().Where(s => subjectIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var courses = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return Results.Ok(new
        {
            homework = lecture.Homework,
            chapters = choices.Select(c => new
            {
                id = c.Id, title = c.Title, subject = subjects.GetValueOrDefault(c.SubjectId, ""), course = courses.GetValueOrDefault(c.CourseId, ""),
                covered = covered.Any(x => x.ChapterId == c.Id && x.LectureId == id),
                doneBefore = c.DoneOn != null || covered.Any(x => x.ChapterId == c.Id && x.LectureId != id)
            })
        });
    }

    /// <summary>At clock-out the teacher can also give the homework and the chapters covered.</summary>
    internal static async Task AfterClockOutAsync(AcademyDbContext db, Guid clockId, string? homework, List<Guid>? chapterIds, CancellationToken ct)
    {
        if (homework is null && chapterIds is null) return;
        var lecture = await db.Lectures.FirstOrDefaultAsync(l => l.ClockId == clockId, ct);
        if (lecture is null) return;
        if (homework is not null) lecture.Homework = Validate.Text(homework, 1000);
        if (chapterIds is not null) await SetChaptersAsync(db, lecture.Id, chapterIds, ct);
        await db.SaveChangesAsync(ct);
    }

    // ---- Called from clock-in and Teaching Studio ----

    /// <summary>Starts the lecture for a clock-in (or a forgotten class entered by hand).</summary>
    internal static void StartForClock(AcademyDbContext db, FacultyClock clock, List<Guid> courseIds, DateTime? endUtc = null)
    {
        var lecture = new Lecture
        {
            Date = AcademyClock.LocalDate(clock.InAtUtc), StartAtUtc = clock.InAtUtc, EndAtUtc = endUtc,
            FacultyId = clock.FacultyId, SubjectId = clock.SubjectId, ClockId = clock.Id
        };
        db.Lectures.Add(lecture);
        SetCourses(db, lecture.Id, [], courseIds);
    }

    /// <summary>The clock-in has ended: the lecture takes its end time and what was taught.</summary>
    internal static async Task FinishForClockAsync(AcademyDbContext db, FacultyClock clock, DateTime end, string? topic, CancellationToken ct)
    {
        var lecture = await db.Lectures.FirstOrDefaultAsync(l => l.ClockId == clock.Id, ct);
        if (lecture is null) return;
        lecture.EndAtUtc = end;
        if (!string.IsNullOrWhiteSpace(topic)) lecture.Topic = Validate.Text(topic, 200);
    }

    /// <summary>A class presented while its teacher is clocked in belongs to that lecture.</summary>
    internal static async Task LinkTeachingSessionAsync(AcademyDbContext db, ICurrentUser user, Guid teachingSessionId, CancellationToken ct)
    {
        var facultyId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FacultyId).FirstOrDefaultAsync(ct);
        if (facultyId is null) return;
        var lecture = await db.Lectures
            .Where(l => l.FacultyId == facultyId && l.EndAtUtc == null && l.TeachingSessionId == null
                        && db.FacultyClocks.Any(c => c.Id == l.ClockId && c.OutAtUtc == null))
            .OrderByDescending(l => l.StartAtUtc)
            .FirstOrDefaultAsync(ct);
        if (lecture is null) return;
        lecture.TeachingSessionId = teachingSessionId;
        var deckId = await db.TeachingSessions.Where(s => s.Id == teachingSessionId).Select(s => s.DeckId).FirstAsync(ct);
        if (lecture.DeckId != deckId) { lecture.DeckId = deckId; lecture.SlidesShown = 0; lecture.SlideCount = 0; }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The running lecture of the signed-in teacher, if they are clocked in.</summary>
    private static async Task<Guid?> RunningLectureAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var facultyId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FacultyId).FirstOrDefaultAsync(ct);
        if (facultyId is null) return null;
        return await db.Lectures
            .Where(l => l.FacultyId == facultyId && l.EndAtUtc == null && db.FacultyClocks.Any(c => c.Id == l.ClockId && c.OutAtUtc == null))
            .OrderByDescending(l => l.StartAtUtc).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// The presenter reports how far into a deck the class has got. While its teacher is clocked in, the running lecture
    /// keeps the deck and the furthest slide reached. Anyone else presenting gets <c>linked: false</c> and stops asking.
    /// </summary>
    private static async Task<IResult> Shown(Guid id, ShownRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (!await db.TeachingDecks.AnyAsync(d => d.Id == id, ct)) return Results.NotFound();
        if (request.Total is < 1 or > 500 || request.Slide < 1 || request.Slide > request.Total)
            return ApiResults.Bad("Slide number out of range.");
        if (await RunningLectureAsync(db, user, ct) is not { } lectureId) return Results.Ok(new { linked = false });
        // A different deck replaces the earlier one: the class moved on to it. Updated in place, so slide changes stay out of the audit log.
        await db.Lectures.Where(l => l.Id == lectureId && l.DeckId != id)
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.DeckId, id).SetProperty(l => l.SlidesShown, 0).SetProperty(l => l.TeachingSessionId, (Guid?)null), ct);
        await db.Lectures.Where(l => l.Id == lectureId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.SlidesShown, l => l.SlidesShown > request.Slide ? l.SlidesShown : request.Slide)
                .SetProperty(l => l.SlideCount, request.Total), ct);
        return Results.Ok(new { linked = true, lectureId });
    }

    /// <summary>
    /// Students absent on each of their last <see cref="AbsentStreakDays"/> or more days with a roll, up to and including
    /// the day. A day counts as absent when the student missed every lecture they were marked in.
    /// </summary>
    private static async Task<List<object>> AbsentStreaksAsync(AcademyDbContext db, DateOnly day, CancellationToken ct)
    {
        var from = day.AddDays(-45);
        var absentToday = db.LectureAttendances.Where(a => a.Mark == AttendanceMark.Absent
            && db.Lectures.Any(l => l.Id == a.LectureId && l.Date == day)).Select(a => a.StudentId);
        var marks = await db.LectureAttendances.AsNoTracking()
            .Where(a => absentToday.Contains(a.StudentId))
            .Join(db.Lectures.Where(l => l.Date >= from && l.Date <= day), a => a.LectureId, l => l.Id, (a, l) => new { a.StudentId, l.Date, a.Mark })
            .ToListAsync(ct);
        var streaks = new List<(Guid Student, int Days, DateOnly Since)>();
        foreach (var student in marks.GroupBy(m => m.StudentId))
        {
            var days = 0;
            var since = day;
            foreach (var d in student.GroupBy(m => m.Date).OrderByDescending(g => g.Key))
            {
                if (d.All(m => m.Mark == AttendanceMark.Excused)) continue;
                if (d.Any(m => m.Mark is AttendanceMark.Present or AttendanceMark.Late)) break;
                days++;
                since = d.Key;
            }
            if (days >= AbsentStreakDays) streaks.Add((student.Key, days, since));
        }
        if (streaks.Count == 0) return [];
        var ids = streaks.Select(s => s.Student).ToList();
        var names = await db.Students.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.FullName, s.Phone, Course = s.Course.Name }).ToDictionaryAsync(s => s.Id, ct);
        return streaks.Where(s => names.ContainsKey(s.Student))
            .OrderByDescending(s => s.Days).ThenBy(s => names[s.Student].FullName)
            .Select(s => (object)new
            {
                studentId = s.Student, name = names[s.Student].FullName, phone = names[s.Student].Phone,
                course = names[s.Student].Course, days = s.Days, since = s.Since
            })
            .ToList();
    }

    /// <summary>A student record's attendance: overall, per subject, and the latest lectures. Only lectures with a roll count.</summary>
    internal static async Task<object> StudentAttendanceAsync(AcademyDbContext db, Guid studentId, int recent, CancellationToken ct)
    {
        var rows = await db.LectureAttendances.AsNoTracking().Where(a => a.StudentId == studentId)
            .Join(db.Lectures, a => a.LectureId, l => l.Id, (a, l) => new
            {
                a.Mark, l.Date, l.StartAtUtc, l.Topic,
                Subject = db.Subjects.Where(s => s.Id == l.SubjectId).Select(s => s.Name).FirstOrDefault(),
                Faculty = db.Faculty.Where(f => f.Id == l.FacultyId).Select(f => f.FullName).FirstOrDefault()
            })
            .ToListAsync(ct);
        static decimal? Percent(int attended, int total) => total == 0 ? null : Math.Round(100m * attended / total, 1);
        var all = rows;
        rows = rows.Where(r => r.Mark != AttendanceMark.Excused).ToList();
        var attended = rows.Count(r => r.Mark != AttendanceMark.Absent);
        return new
        {
            lectures = rows.Count,
            excused = all.Count - rows.Count,
            present = rows.Count(r => r.Mark == AttendanceMark.Present),
            late = rows.Count(r => r.Mark == AttendanceMark.Late),
            absent = rows.Count(r => r.Mark == AttendanceMark.Absent),
            percent = Percent(attended, rows.Count),
            subjects = rows.GroupBy(r => r.Subject ?? "Other")
                .Select(g => new
                {
                    subject = g.Key, lectures = g.Count(), attended = g.Count(r => r.Mark != AttendanceMark.Absent),
                    percent = Percent(g.Count(r => r.Mark != AttendanceMark.Absent), g.Count())
                })
                .OrderBy(s => s.subject).ToList(),
            recent = all.OrderByDescending(r => r.StartAtUtc).Take(recent)
                .Select(r => new { r.Date, r.StartAtUtc, subject = r.Subject, faculty = r.Faculty, r.Topic, mark = r.Mark.ToString() }).ToList()
        };
    }
}
