using System.Globalization;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Web;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// Attendance over time: the monthly register of a course (students by dates, like the paper register) and the
/// insights page (weekly trend, by course and subject, teachers against the timetable, students below 75%).
/// </summary>
public static class LectureReports
{
    public static void MapLectureReportEndpoints(this RouteGroupBuilder academy)
    {
        var group = academy.MapGroup("/lectures");
        group.MapGet("/register", Register).RequirePermission(Permissions.LecturesManage);
        group.MapGet("/register/excel", RegisterExcel).RequirePermission(Permissions.LecturesManage);
        group.MapGet("/insights", Insights).RequirePermission(Permissions.LecturesManage);
    }

    private static bool Counts(AttendanceMark m) => m != AttendanceMark.Excused;
    private static bool Attended(AttendanceMark m) => m is AttendanceMark.Present or AttendanceMark.Late;
    private static decimal? Percent(int attended, int total) => total == 0 ? null : Math.Round(100m * attended / total, 1);

    private static string Letter(AttendanceMark m) => m switch
    {
        AttendanceMark.Present => "P", AttendanceMark.Late => "L", AttendanceMark.Absent => "A", _ => "E"
    };

    // ---- Monthly register ----

    private sealed record RegisterData(
        Guid CourseId, string CourseName, DateOnly Month, List<(DateOnly Date, int Lectures, string? Holiday)> Days,
        List<(Guid Id, string Name, Dictionary<DateOnly, string> Cells, int Lectures, int Attended, int Late, int Absent, int Excused)> Students);

    private static async Task<(RegisterData? Data, IResult? Error)> LoadRegisterAsync(Guid? courseId, string? month, AcademyDbContext db, CancellationToken ct)
    {
        var course = await db.Courses.AsNoTracking().Where(c => c.Id == courseId).Select(c => new { c.Id, c.Name }).FirstOrDefaultAsync(ct);
        if (course is null) return (null, ApiResults.Bad("Pick a course."));
        var today = AcademyClock.LocalDate(DateTime.UtcNow);
        var first = DateOnly.TryParseExact(month ?? "", "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
            ? m : new DateOnly(today.Year, today.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);

        var lectures = await db.Lectures.AsNoTracking()
            .Where(l => l.Date >= first && l.Date <= last && db.LectureCourses.Any(c => c.LectureId == l.Id && c.CourseId == course.Id))
            .Select(l => new { l.Id, l.Date }).ToListAsync(ct);
        var ids = lectures.Select(l => l.Id).ToList();
        var marks = await db.LectureAttendances.AsNoTracking().Where(a => ids.Contains(a.LectureId))
            .Select(a => new { a.LectureId, a.StudentId, a.Mark }).ToListAsync(ct);
        var holidays = await db.Holidays.AsNoTracking().Where(h => h.Date >= first && h.Date <= last).ToDictionaryAsync(h => h.Date, h => h.Name, ct);

        var year = await db.AcademicYears.Where(y => y.StartDate <= last && y.EndDate >= first).OrderByDescending(y => y.StartDate)
            .Select(y => (Guid?)y.Id).FirstOrDefaultAsync(ct);
        var markedIds = marks.Select(x => x.StudentId).Distinct().ToList();
        var students = await db.Students.AsNoTracking()
            .Where(s => (s.CourseId == course.Id && s.Active && (year == null || s.AcademicYearId == year)) || markedIds.Contains(s.Id))
            .OrderBy(s => s.FullName).Select(s => new { s.Id, s.FullName }).ToListAsync(ct);

        var dateOf = lectures.ToDictionary(l => l.Id, l => l.Date);
        var days = lectures.Select(l => l.Date).Concat(holidays.Keys).Distinct().Order()
            .Select(d => (d, lectures.Count(l => l.Date == d), holidays.TryGetValue(d, out var h) ? h : null)).ToList();
        var rows = students.Select(s =>
        {
            var own = marks.Where(x => x.StudentId == s.Id).ToList();
            var cells = own.GroupBy(x => dateOf[x.LectureId]).ToDictionary(g => g.Key, g =>
            {
                var list = g.Select(x => x.Mark).ToList();
                if (list.Distinct().Count() == 1) return Letter(list[0]);
                var counted = list.Where(Counts).ToList();
                return $"{counted.Count(Attended)}/{counted.Count}";
            });
            var countedAll = own.Where(x => Counts(x.Mark)).ToList();
            return (s.Id, s.FullName, cells, countedAll.Count, countedAll.Count(x => Attended(x.Mark)),
                own.Count(x => x.Mark == AttendanceMark.Late), own.Count(x => x.Mark == AttendanceMark.Absent), own.Count(x => x.Mark == AttendanceMark.Excused));
        }).ToList();
        return (new RegisterData(course.Id, course.Name, first, days, rows), null);
    }

    private static async Task<IResult> Register(Guid? courseId, string? month, AcademyDbContext db, CancellationToken ct)
    {
        var courses = await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var picked = courseId ?? courses.FirstOrDefault()?.Id;
        if (picked is null) return Results.Ok(new { courses, register = (object?)null });
        var (data, error) = await LoadRegisterAsync(picked, month, db, ct);
        if (error is not null) return error;
        var r = data!;
        return Results.Ok(new
        {
            courses,
            register = new
            {
                courseId = r.CourseId, courseName = r.CourseName, month = r.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                days = r.Days.Select(d => new { date = d.Date, lectures = d.Lectures, holiday = d.Holiday }),
                students = r.Students.Select(s => new
                {
                    id = s.Id, name = s.Name, cells = s.Cells.ToDictionary(c => c.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), c => c.Value),
                    lectures = s.Lectures, attended = s.Attended, late = s.Late, absent = s.Absent, excused = s.Excused,
                    percent = Percent(s.Attended, s.Lectures)
                })
            }
        });
    }

    private static async Task<IResult> RegisterExcel(Guid? courseId, string? month, AcademyDbContext db, CancellationToken ct)
    {
        var (data, error) = await LoadRegisterAsync(courseId, month, db, ct);
        if (error is not null) return error;
        var r = data!;
        using var book = new XLWorkbook();
        var headers = new List<string> { "Student" };
        headers.AddRange(r.Days.Select(d => d.Date.ToString("dd MMM", CultureInfo.InvariantCulture) + (d.Holiday is null ? "" : " (holiday)")));
        headers.AddRange(["Attended", "Lectures", "Late", "Absent", "On leave", "%"]);
        Excel.Sheet(book, "Register", headers.ToArray(), r.Students.Select(s =>
        {
            var row = new List<object?> { s.Name };
            row.AddRange(r.Days.Select(d => (object?)(s.Cells.TryGetValue(d.Date, out var c) ? c : d.Holiday is null ? "" : "H")));
            row.AddRange([s.Attended, s.Lectures, s.Late, s.Absent, s.Excused, Percent(s.Attended, s.Lectures)]);
            return row.ToArray();
        }));
        var name = new string(r.CourseName.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-').ToLowerInvariant();
        return Excel.File(book, $"register-{name}-{r.Month:yyyy-MM}.xlsx");
    }

    // ---- Insights ----

    private static async Task<IResult> Insights(int? weeks, AcademyDbContext db, CancellationToken ct)
    {
        var span = Math.Clamp(weeks ?? 8, 1, 26);
        var today = AcademyClock.LocalDate(DateTime.UtcNow);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var from = monday.AddDays(-7 * (span - 1));
        var nowLocal = AcademyClock.ToLocal(DateTime.UtcNow);

        var lectures = await db.Lectures.AsNoTracking().Where(l => l.Date >= from && l.Date <= today)
            .Select(l => new
            {
                l.Id, l.Date, l.StartAtUtc, l.EndAtUtc, l.FacultyId, rollTaken = l.RollTakenAtUtc != null,
                Subject = db.Subjects.Where(s => s.Id == l.SubjectId).Select(s => s.Name).FirstOrDefault(),
                Courses = db.LectureCourses.Where(c => c.LectureId == l.Id).Select(c => c.CourseId).ToList()
            })
            .ToListAsync(ct);
        var ids = lectures.Select(l => l.Id).ToList();
        var marks = await db.LectureAttendances.AsNoTracking().Where(a => ids.Contains(a.LectureId) && a.Mark != AttendanceMark.Excused)
            .Select(a => new { a.LectureId, a.StudentId, a.Mark }).ToListAsync(ct);
        var byLecture = lectures.ToDictionary(l => l.Id);
        var studentIds = marks.Select(m => m.StudentId).Distinct().ToList();
        var students = await db.Students.AsNoTracking().Where(s => studentIds.Contains(s.Id))
            .Select(s => new { s.Id, s.FullName, s.Phone, s.CourseId, Course = s.Course.Name }).ToDictionaryAsync(s => s.Id, ct);
        var courseNames = await db.Courses.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var facultyNames = await db.Faculty.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.FullName, ct);

        var weekly = Enumerable.Range(0, span).Select(i =>
        {
            var start = from.AddDays(7 * i);
            var inWeek = lectures.Where(l => l.Date >= start && l.Date < start.AddDays(7)).Select(l => l.Id).ToHashSet();
            var m = marks.Where(x => inWeek.Contains(x.LectureId)).ToList();
            return new { weekStart = start, lectures = inWeek.Count, marked = m.Count, percent = Percent(m.Count(x => Attended(x.Mark)), m.Count) };
        }).ToList();

        var byCourse = marks.Where(m => students.ContainsKey(m.StudentId)).GroupBy(m => students[m.StudentId].CourseId)
            .Select(g => new
            {
                courseId = g.Key, name = courseNames.GetValueOrDefault(g.Key, ""),
                lectures = lectures.Count(l => l.Courses.Contains(g.Key)), percent = Percent(g.Count(x => Attended(x.Mark)), g.Count())
            })
            .OrderBy(c => c.percent).ToList();
        var bySubject = marks.GroupBy(m => byLecture[m.LectureId].Subject ?? "No subject")
            .Select(g => new { name = g.Key, lectures = g.Select(x => x.LectureId).Distinct().Count(), percent = Percent(g.Count(x => Attended(x.Mark)), g.Count()) })
            .OrderBy(s => s.percent).ToList();

        // Teachers against the timetable: each slot that was held or is over 15 minutes past its start, holidays left out.
        var slots = await ClassPlanningEndpoints.SlotsAsync(db, ct);
        var holidays = (await db.Holidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= today).Select(h => h.Date).ToListAsync(ct)).ToHashSet();
        var planned = new List<(Guid? FacultyId, Guid? LectureId, int Late)>();
        for (var d = from; d <= today; d = d.AddDays(1))
        {
            if (holidays.Contains(d)) continue;
            var date = d;
            var held = lectures.Where(l => l.Date == date).Select(l => (l.Id, l.StartAtUtc, (IReadOnlyCollection<Guid>)l.Courses));
            foreach (var m in ClassPlanningEndpoints.MatchSlots(slots, held, date))
                if (m.LectureId is not null || date.ToDateTime(m.Slot.StartTime).AddMinutes(15) < nowLocal)
                    planned.Add((m.Slot.FacultyId, m.LectureId, m.LateMinutes));
        }
        var facultyIds = lectures.Where(l => l.FacultyId != null).Select(l => l.FacultyId!.Value)
            .Union(planned.Where(p => p.FacultyId != null).Select(p => p.FacultyId!.Value)).Distinct();
        var teachers = facultyIds.Select(f =>
        {
            var own = lectures.Where(l => l.FacultyId == f).ToList();
            var slotsOwn = planned.Where(p => p.FacultyId == f).ToList();
            var heldSlots = slotsOwn.Where(p => p.LectureId != null).ToList();
            return new
            {
                facultyId = f, name = facultyNames.GetValueOrDefault(f, ""), lectures = own.Count,
                minutes = own.Where(l => l.EndAtUtc != null).Sum(l => (int)(l.EndAtUtc!.Value - l.StartAtUtc).TotalMinutes),
                planned = slotsOwn.Count, missed = slotsOwn.Count - heldSlots.Count,
                lateStarts = heldSlots.Count(p => p.Late > 5),
                averageLateMinutes = heldSlots.Count == 0 ? 0 : (int)Math.Round(heldSlots.Average(p => p.Late)),
                rollsTaken = own.Count(l => l.rollTaken),
                rollsPercent = Percent(own.Count(l => l.rollTaken), own.Count(l => l.Courses.Count > 0))
            };
        }).OrderBy(t => t.name).ToList();

        var low = marks.GroupBy(m => m.StudentId).Where(g => students.ContainsKey(g.Key))
            .Select(g => new
            {
                studentId = g.Key, name = students[g.Key].FullName, phone = students[g.Key].Phone, course = students[g.Key].Course,
                lectures = g.Count(), attended = g.Count(x => Attended(x.Mark)), percent = Percent(g.Count(x => Attended(x.Mark)), g.Count())
            })
            .Where(s => s.lectures >= 4 && s.percent < ClassPlanningEndpoints.LowAttendancePercent)
            .OrderBy(s => s.percent).ThenBy(s => s.name).ToList();

        return Results.Ok(new
        {
            from, to = today, weeks = span, threshold = ClassPlanningEndpoints.LowAttendancePercent,
            summary = new
            {
                lectures = lectures.Count,
                percent = Percent(marks.Count(x => Attended(x.Mark)), marks.Count),
                planned = planned.Count,
                missed = planned.Count(p => p.LectureId == null),
                lowAttendance = low.Count
            },
            weekly, byCourse, bySubject, teachers, lowAttendance = low
        });
    }
}
