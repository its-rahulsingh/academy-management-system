using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Academy.Api.Features;
using Academy.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Tests;

/// <summary>The timetable, syllabus progress, homework, holidays, student leave, the monthly register and insights.</summary>
[Collection(AppCollection.Name)]
public sealed class ClassPlanningTests(AppFactory factory)
{
    private static DateOnly Today => AcademyClock.LocalDate(DateTime.UtcNow);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static async Task<string> QrAsync(TestAcademy academy) =>
        (await academy.Admin.GetJsonAsync("/api/attendance/qr"))["code"]!.GetValue<string>();

    private Task BackdateClockAsync(Guid facultyId, DateTime inAtUtc) =>
        factory.WithDbAsync(async db =>
        {
            await db.FacultyClocks.IgnoreQueryFilters().Where(c => c.FacultyId == facultyId && c.OutAtUtc == null)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.InAtUtc, inAtUtc));
            return await db.Lectures.IgnoreQueryFilters().Where(l => l.FacultyId == facultyId && l.EndAtUtc == null)
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.StartAtUtc, inAtUtc));
        });

    private static object Marks(params (Guid id, string mark)[] marks) =>
        new { marks = marks.Select(m => new { studentId = m.id, mark = m.mark }).ToArray() };

    private static async Task<Guid> LectureAsync(TestAcademy academy, DateOnly date, Guid course, string start = "10:00", string end = "11:00", Guid? subject = null)
    {
        var made = await academy.Admin.PostAsJsonAsync("/api/lectures", new { date = Iso(date), startTime = start, endTime = end, courseIds = new[] { course }, subjectId = subject });
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        return (await made.ReadJsonAsync())["id"]!.GetValue<Guid>();
    }

    private static async Task<Guid> TeacherAsync(TestAcademy academy, Guid subject)
    {
        var response = await academy.Admin.PostAsJsonAsync("/api/faculty", new { fullName = "Navin Saw", payType = "Hourly", hourlyRate = 600, agreedPayout = 50000, subjectIds = new[] { subject } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.ReadJsonAsync())["id"]!.GetValue<Guid>();
    }

    [Fact]
    public async Task The_timetable_suggests_courses_at_clock_in_and_the_day_view_shows_missed_and_late_classes()
    {
        var local = AcademyClock.ToLocal(DateTime.UtcNow);
        if (local.Hour < 3 || local.Hour >= 23) return; // the slots below must fall inside today

        var academy = await factory.NewAcademyAsync();
        var physics = await academy.NewSubjectAsync("Physics");
        var a = await academy.NewCourseAsync("Class 11 A");
        var b = await academy.NewCourseAsync("Class 11 B");
        await academy.NewStudentAsync(a, name: "Asha Rao");
        await academy.NewStudentAsync(b, name: "Ravi Kumar");
        var facultyId = await TeacherAsync(academy, physics);
        var portal = await FacultyPortalTests.PortalAsync(academy, facultyId);
        string At(int minutes) => local.AddMinutes(minutes).ToString("HH:mm");
        var day = (int)local.DayOfWeek;

        // Class 11 A has physics with this teacher now; class 11 B had a class two hours ago.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/timetable",
            new { courseId = a, day, startTime = At(-10), endTime = At(50), subjectId = physics, facultyId })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/timetable",
            new { courseId = b, day, startTime = At(-120), endTime = At(-60) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await academy.Admin.PostAsJsonAsync("/api/timetable",
            new { courseId = a, day, startTime = At(0), endTime = At(30) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync("/api/timetable",
            new { courseId = a, day, startTime = At(30), endTime = At(0) })).StatusCode);
        Assert.Single((await portal.GetJsonAsync("/api/timetable/mine")).AsArray());
        Assert.Equal(2, (await academy.Admin.GetJsonAsync("/api/timetable")).AsArray().Count);

        var suggested = (await portal.GetJsonAsync("/api/lectures/options"))["suggested"]!;
        Assert.Equal([a], suggested["courseIds"]!.AsArray().Select(x => x!.GetValue<Guid>()));
        Assert.Equal(physics, suggested["subjectId"]!.GetValue<Guid>());

        // The teacher clocks in 8 minutes into the class.
        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync("/api/me/faculty/clock/in",
            new { method = "Qr", code = await QrAsync(academy), subjectId = physics, courseIds = new[] { a } })).StatusCode);
        await BackdateClockAsync(facultyId, DateTime.UtcNow.AddMinutes(-2));

        var dayView = await academy.Admin.GetJsonAsync($"/api/lectures?date={Iso(Today)}");
        Assert.Equal(2, dayView["summary"]!["planned"]!.GetValue<int>());
        Assert.Equal(1, dayView["summary"]!["missed"]!.GetValue<int>());
        Assert.Equal(b, dayView["missedSlots"]!.AsArray().Single()!["courseId"]!.GetValue<Guid>());
        Assert.InRange(dayView["lectures"]!.AsArray().Single()!["slot"]!["lateMinutes"]!.GetValue<int>(), 7, 9);

        // On a holiday nothing is expected.
        var holiday = await academy.Admin.PostAsJsonAsync("/api/holidays", new { date = Iso(Today), name = "Founders' Day" });
        Assert.Equal(HttpStatusCode.OK, holiday.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await academy.Admin.PostAsJsonAsync("/api/holidays", new { date = Iso(Today), name = "Again" })).StatusCode);
        dayView = await academy.Admin.GetJsonAsync($"/api/lectures?date={Iso(Today)}");
        Assert.Equal("Founders' Day", dayView["holiday"]!.GetValue<string>());
        Assert.Empty(dayView["missedSlots"]!.AsArray());
        Assert.Empty(dayView["coursesWithoutLecture"]!.AsArray());

        // Insights count the teacher's late start and the missed class only on working days.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync($"/api/holidays/{(await holiday.ReadJsonAsync())["id"]}")).StatusCode);
        var insights = await academy.Admin.GetJsonAsync("/api/lectures/insights?weeks=1");
        var teacher = insights["teachers"]!.AsArray().Single()!;
        Assert.Equal(1, teacher["planned"]!.GetValue<int>());
        Assert.Equal(0, teacher["missed"]!.GetValue<int>());
        Assert.Equal(1, teacher["lateStarts"]!.GetValue<int>());
        Assert.Equal(1, insights["summary"]!["missed"]!.GetValue<int>());

        // Staff manage the timetable; teachers and accountants do not.
        var staff = await academy.NewUserAsync("Staff");
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/timetable")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await portal.GetAsync("/api/timetable")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await academy.NewUserAsync("Accountant")).GetAsync("/api/lectures/insights")).StatusCode);
    }

    [Fact]
    public async Task Chapters_and_homework_given_at_clock_out_show_in_the_syllabus_and_to_students()
    {
        var academy = await factory.NewAcademyAsync();
        var maths = await academy.NewSubjectAsync("Maths");
        var course = await academy.NewCourseWithSubjectsAsync("Class 10", maths);
        var asha = await academy.NewStudentAsync(course, name: "Asha Rao");
        var facultyId = await TeacherAsync(academy, maths);
        var portal = await FacultyPortalTests.PortalAsync(academy, facultyId);

        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync("/api/syllabus", new { courseId = course, subjectId = maths, titles = new[] { " " } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/syllabus",
            new { courseId = course, subjectId = maths, titles = new[] { "Real numbers", "Polynomials", "Quadratic equations" } })).StatusCode);
        var chapters = (await academy.Admin.GetJsonAsync($"/api/syllabus?courseId={course}"))["subjects"]!.AsArray().Single()!["chapters"]!.AsArray();
        Guid Chapter(int i) => chapters[i]!["id"]!.GetValue<Guid>();

        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync("/api/me/faculty/clock/in",
            new { method = "Qr", code = await QrAsync(academy), subjectId = maths, courseIds = new[] { course } })).StatusCode);
        var lectureId = (await portal.GetJsonAsync("/api/me/faculty/clock"))["running"]!["lecture"]!["id"]!.GetValue<Guid>();
        Assert.Equal(3, (await portal.GetJsonAsync($"/api/lectures/{lectureId}/chapters"))["chapters"]!.AsArray().Count);
        await BackdateClockAsync(facultyId, DateTime.UtcNow.AddMinutes(-45));
        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync("/api/me/faculty/clock/out", new
        {
            method = "Qr", code = await QrAsync(academy), topic = "Euclid's lemma", homework = "Exercise 1.1, Q1–4", chapterIds = new[] { Chapter(0), Guid.NewGuid() }
        })).StatusCode);

        // One chapter taught, one ticked by hand; the order can change.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/syllabus/{Chapter(2)}", new { title = "Quadratic equations", done = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsync($"/api/syllabus/{Chapter(2)}/move?up=true", null)).StatusCode);
        var subject = (await academy.Admin.GetJsonAsync($"/api/syllabus?courseId={course}"))["subjects"]!.AsArray().Single()!;
        Assert.Equal(2, subject["done"]!.GetValue<int>());
        Assert.Equal(["Real numbers", "Quadratic equations", "Polynomials"], subject["chapters"]!.AsArray().Select(c => c!["title"]!.GetValue<string>()));
        Assert.Equal(Iso(Today), subject["chapters"]![0]!["taughtOn"]![0]!.GetValue<string>());

        var card = (await academy.Admin.GetJsonAsync($"/api/lectures?date={Iso(Today)}"))["lectures"]!.AsArray().Single()!;
        Assert.Equal("Exercise 1.1, Q1–4", card["homework"]!.GetValue<string>());
        Assert.Equal(["Real numbers"], card["chapters"]!.AsArray().Select(c => c!.GetValue<string>()));

        var email = $"asha-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{asha}/login", new { email, password = "asha1" })).StatusCode);
        var student = factory.NewBrowser();
        await student.LoginAsync(academy.Code, email, "asha1");
        var me = await student.GetJsonAsync("/api/me/student");
        Assert.Equal(2, me["syllabus"]!.AsArray().Single()!["done"]!.GetValue<int>());
        Assert.Equal("Exercise 1.1, Q1–4", me["homework"]!.AsArray().Single()!["homework"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync($"/api/syllabus?courseId={course}")).StatusCode);
    }

    [Fact]
    public async Task Approved_leave_excuses_absences_and_the_register_and_insights_show_attendance()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync("Class 9");
        var asha = await academy.NewStudentAsync(course, name: "Asha Rao");
        var ravi = await academy.NewStudentAsync(course, name: "Ravi Kumar");

        // Five days of lectures: Asha mostly absent, Ravi always present.
        var lectures = new Dictionary<int, Guid>();
        string[] ashaMarks = ["Absent", "Present", "Absent", "Absent", "Absent"];
        for (var i = 0; i < 5; i++)
        {
            var date = Today.AddDays(i - 4);
            var id = await LectureAsync(academy, date, course, "00:10", "00:50");
            lectures[i] = id;
            Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/lectures/{id}/roll", Marks((asha, ashaMarks[i]), (ravi, "Present")))).StatusCode);
        }

        // Asha asks for leave for the day before yesterday; the office approves it.
        var email = $"asha-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{asha}/login", new { email, password = "asha1" })).StatusCode);
        var student = factory.NewBrowser();
        await student.LoginAsync(academy.Code, email, "asha1");
        var leaveDay = Iso(Today.AddDays(-1));
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsJsonAsync("/api/me/student/leaves", new { fromDate = leaveDay, toDate = leaveDay, reason = "" })).StatusCode);
        var asked = await (await student.PostAsJsonAsync("/api/me/student/leaves", new { fromDate = leaveDay, toDate = leaveDay, reason = "Fever" })).ReadJsonAsync();
        Assert.Equal("Pending", asked["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, (await student.GetAsync("/api/leaves")).StatusCode);
        var pending = (await academy.Admin.GetJsonAsync("/api/leaves?status=Pending"))["leaves"]!.AsArray().Single()!;
        Assert.Equal("Asha Rao", pending["studentName"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync($"/api/leaves/{asked["id"]}/decide", new { approve = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await academy.Admin.PostAsJsonAsync($"/api/leaves/{asked["id"]}/decide", new { approve = false })).StatusCode);
        Assert.Equal("Approved", (await student.GetJsonAsync("/api/me/student/leaves")).AsArray().Single()!["status"]!.GetValue<string>());

        // That day's absence is now "on leave" and does not count; the roll shows her as on leave.
        var roll = await academy.Admin.GetJsonAsync($"/api/lectures/{lectures[3]}/roll");
        var ashaRow = roll["students"]!.AsArray().Single(s => s!["id"]!.GetValue<Guid>() == asha)!;
        Assert.Equal("Excused", ashaRow["mark"]!.GetValue<string>());
        Assert.True(ashaRow["onLeave"]!.GetValue<bool>());
        var attendance = (await student.GetJsonAsync("/api/me/student"))["attendance"]!;
        Assert.Equal(4, attendance["lectures"]!.GetValue<int>());
        Assert.Equal(1, attendance["excused"]!.GetValue<int>());
        Assert.Equal(25m, attendance["percent"]!.GetValue<decimal>());

        // The register of today's month: P / A / E by day, and the Excel.
        var month = Today.ToString("yyyy-MM");
        var register = (await academy.Admin.GetJsonAsync($"/api/lectures/register?courseId={course}&month={month}"))["register"]!;
        var ashaReg = register["students"]!.AsArray().Single(s => s!["id"]!.GetValue<Guid>() == asha)!;
        Assert.Equal("A", ashaReg["cells"]![Iso(Today)]!.GetValue<string>());
        if (Today.AddDays(-1).Month == Today.Month) Assert.Equal("E", ashaReg["cells"]![leaveDay]!.GetValue<string>());
        var raviReg = register["students"]!.AsArray().Single(s => s!["id"]!.GetValue<Guid>() == ravi)!;
        Assert.Equal(100m, raviReg["percent"]!.GetValue<decimal>());
        var excel = await academy.Admin.GetAsync($"/api/lectures/register/excel?courseId={course}&month={month}");
        Assert.Equal(HttpStatusCode.OK, excel.StatusCode);
        Assert.True((await excel.Content.ReadAsByteArrayAsync()).Length > 1000);

        // Insights: Asha is below 75%, Ravi is not.
        var insights = await academy.Admin.GetJsonAsync("/api/lectures/insights?weeks=4");
        var low = insights["lowAttendance"]!.AsArray().Single()!;
        Assert.Equal("Asha Rao", low["name"]!.GetValue<string>());
        Assert.Equal(25m, low["percent"]!.GetValue<decimal>());
        Assert.Equal(5, insights["summary"]!["lectures"]!.GetValue<int>());

        // Withdrawing the leave puts the absence back.
        var leaveId = (await academy.Admin.GetJsonAsync("/api/leaves"))["leaves"]!.AsArray().Single()!["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync($"/api/leaves/{leaveId}")).StatusCode);
        Assert.Equal(0, (await student.GetJsonAsync("/api/me/student"))["attendance"]!["excused"]!.GetValue<int>());

        // The office can record approved leave directly.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/leaves",
            new { studentId = ravi, fromDate = Iso(Today), toDate = Iso(Today.AddDays(2)), reason = "Family function" })).StatusCode);
        Assert.Equal("Approved", (await academy.Admin.GetJsonAsync("/api/leaves"))["leaves"]!.AsArray().Single()!["status"]!.GetValue<string>());
    }
}
