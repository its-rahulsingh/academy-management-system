using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Academy.Api.Features;
using Academy.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Tests;

/// <summary>Lectures: one per class taught, with its courses, topic, presentation and the roll.</summary>
[Collection(AppCollection.Name)]
public sealed class LectureTests(AppFactory factory)
{
    private static async Task<string> QrAsync(TestAcademy academy) =>
        (await academy.Admin.GetJsonAsync("/api/attendance/qr"))["code"]!.GetValue<string>();

    private static string Today => AcademyClock.LocalDate(DateTime.UtcNow).ToString("yyyy-MM-dd");

    private static async Task<JsonNode> DayAsync(HttpClient client, string? date = null) =>
        await client.GetJsonAsync($"/api/lectures?date={date ?? Today}");

    private static object Marks(params (Guid id, string mark)[] marks) =>
        new { marks = marks.Select(m => new { studentId = m.id, mark = m.mark }).ToArray() };

    [Fact]
    public async Task A_clock_in_with_courses_becomes_a_lecture_the_teacher_takes_the_roll_for()
    {
        var academy = await factory.NewAcademyAsync();
        var maths = await academy.NewCourseAsync("Class 10 Maths");
        var science = await academy.NewCourseAsync("Class 10 Science");
        var empty = await academy.NewCourseAsync("Class 12 Commerce");
        var asha = await academy.NewStudentAsync(maths, name: "Asha Rao");
        var ravi = await academy.NewStudentAsync(maths, name: "Ravi Kumar");
        var meera = await academy.NewStudentAsync(science, name: "Meera Iyer");
        await academy.NewStudentAsync(empty, name: "Kabir Shah");
        var facultyId = await FacultyPortalTests.FacultyAsync(academy, teachingAccess: "Create");
        var portal = await FacultyPortalTests.PortalAsync(academy, facultyId);

        var options = await portal.GetJsonAsync("/api/lectures/options");
        Assert.Equal(3, options["courses"]!.AsArray().Count);

        // Clocking in with two batches starts the lecture.
        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync("/api/me/faculty/clock/in",
            new { method = "Qr", code = await QrAsync(academy), courseIds = new[] { maths, science } })).StatusCode);
        var running = (await portal.GetJsonAsync("/api/me/faculty/clock"))["running"]!["lecture"]!;
        var lectureId = running["id"]!.GetValue<Guid>();
        Assert.False(running["rollTaken"]!.GetValue<bool>());
        Assert.Equal(2, running["courses"]!.AsArray().Count);

        // The class list is both batches; Ravi absent, Meera late.
        var roll = await portal.GetJsonAsync($"/api/lectures/{lectureId}/roll");
        Assert.Equal(3, roll["students"]!.AsArray().Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await portal.PutAsJsonAsync($"/api/lectures/{lectureId}/roll",
            Marks((asha, "Present"), (Guid.NewGuid(), "Absent")))).StatusCode);
        var saved = await (await portal.PutAsJsonAsync($"/api/lectures/{lectureId}/roll",
            Marks((asha, "Present"), (ravi, "Absent"), (meera, "Late")))).ReadJsonAsync();
        Assert.Equal(1, saved["present"]!.GetValue<int>());
        Assert.Equal(1, saved["late"]!.GetValue<int>());
        Assert.Equal(1, saved["absent"]!.GetValue<int>());
        Assert.True((await portal.GetJsonAsync("/api/me/faculty/clock"))["running"]!["lecture"]!["rollTaken"]!.GetValue<bool>());

        // A presentation opened while clocked in is linked to the lecture.
        var deck = (await (await portal.PostAsJsonAsync("/api/teaching/decks",
            new { title = "Quadratics", subject = "Maths", notes = "Q1. Solve x^2 = 4\nQ2. Factorise x^2 - 1" })).ReadJsonAsync())["deck"]!["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync($"/api/teaching/decks/{deck}/sessions", new { })).StatusCode);
        async Task<JsonNode> ShownAsync(HttpClient client, int slide) =>
            await (await client.PostAsJsonAsync($"/api/teaching/decks/{deck}/shown", new { slide, total = 3 })).ReadJsonAsync();
        Assert.True((await ShownAsync(portal, 2))["linked"]!.GetValue<bool>());
        Assert.True((await ShownAsync(portal, 1))["linked"]!.GetValue<bool>()); // going back keeps the furthest slide
        Assert.False((await ShownAsync(academy.Admin, 3))["linked"]!.GetValue<bool>()); // not clocked in
        Assert.Equal(HttpStatusCode.BadRequest, (await portal.PostAsJsonAsync($"/api/teaching/decks/{deck}/shown", new { slide = 4, total = 3 })).StatusCode);

        // Clocking out ends the lecture and keeps the topic.
        await factory.WithDbAsync(db => db.FacultyClocks.IgnoreQueryFilters().Where(c => c.FacultyId == facultyId && c.OutAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.InAtUtc, DateTime.UtcNow.AddMinutes(-60))));
        Assert.Equal(HttpStatusCode.OK, (await portal.PostAsJsonAsync("/api/me/faculty/clock/out",
            new { method = "Qr", code = await QrAsync(academy), topic = "Quadratic equations" })).StatusCode);

        // The office sees the whole day in one place.
        var day = await DayAsync(academy.Admin);
        var card = day["lectures"]!.AsArray().Single()!;
        Assert.Equal("Done", card["status"]!.GetValue<string>());
        Assert.Equal("Navin Saw", card["facultyName"]!.GetValue<string>());
        Assert.Equal("Quadratic equations", card["topic"]!.GetValue<string>());
        Assert.Equal("Quadratics", card["deck"]!["title"]!.GetValue<string>());
        Assert.Equal(2, card["deck"]!["slidesShown"]!.GetValue<int>());
        Assert.Equal(3, card["deck"]!["slideCount"]!.GetValue<int>());
        Assert.Equal(3, card["expected"]!.GetValue<int>());
        Assert.Equal(["Ravi Kumar"], card["absentees"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["Meera Iyer"], card["lateNames"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.False(card["byOffice"]!.GetValue<bool>());
        var summary = day["summary"]!;
        Assert.Equal(1, summary["lectures"]!.GetValue<int>());
        Assert.Equal(1, summary["absent"]!.GetValue<int>());
        Assert.Equal(1, summary["absentStudents"]!.GetValue<int>());
        Assert.Equal(0, summary["rollsMissing"]!.GetValue<int>());
        Assert.Equal("Ravi Kumar", day["absentStudents"]!.AsArray().Single()!["name"]!.GetValue<string>());
        Assert.Equal(empty, day["coursesWithoutLecture"]!.AsArray().Single()!["id"]!.GetValue<Guid>());

        // Ravi's report card and his own portal show the absence.
        var raviCard = (await academy.Admin.GetJsonAsync($"/api/tests/report-cards/{ravi}"))["attendance"]!;
        Assert.Equal(1, raviCard["lectures"]!.GetValue<int>());
        Assert.Equal(0m, raviCard["percent"]!.GetValue<decimal>());
        var email = $"ravi-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{ravi}/login", new { email, password = "ravi1" })).StatusCode);
        var student = factory.NewBrowser();
        await student.LoginAsync(academy.Code, email, "ravi1");
        var mine = (await student.GetJsonAsync("/api/me/student"))["attendance"]!;
        Assert.Equal("Absent", mine["recent"]!.AsArray().Single()!["mark"]!.GetValue<string>());
        Assert.Equal("Quadratic equations", mine["recent"]!.AsArray().Single()!["topic"]!.GetValue<string>());
        Assert.Equal(100m, (await academy.Admin.GetJsonAsync($"/api/tests/report-cards/{asha}"))["attendance"]!["percent"]!.GetValue<decimal>());

        // The office can correct the roll; the teacher's own list shows it as taken.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/lectures/{lectureId}/roll",
            Marks((asha, "Present"), (ravi, "Present"), (meera, "Present")))).StatusCode);
        Assert.Equal(0, (await DayAsync(academy.Admin))["summary"]!["absent"]!.GetValue<int>());
        Assert.Equal(100m, (await student.GetJsonAsync("/api/me/student"))["attendance"]!["percent"]!.GetValue<decimal>());
        Assert.True((await portal.GetJsonAsync("/api/lectures/mine")).AsArray().Single()!["rollTaken"]!.GetValue<bool>());

        // A clock-in lecture cannot be deleted from here; the Excel downloads.
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.DeleteAsync($"/api/lectures/{lectureId}")).StatusCode);
        var excel = await academy.Admin.GetAsync($"/api/lectures/excel?date={Today}");
        Assert.Equal(HttpStatusCode.OK, excel.StatusCode);
        Assert.True((await excel.Content.ReadAsByteArrayAsync()).Length > 1000);
    }

    [Fact]
    public async Task The_office_records_lectures_and_only_the_right_people_see_or_change_them()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync("Class 9");
        var asha = await academy.NewStudentAsync(course, name: "Asha Rao");
        var facultyId = await FacultyPortalTests.FacultyAsync(academy);
        var portal = await FacultyPortalTests.PortalAsync(academy, facultyId);
        var otherTeacher = await FacultyPortalTests.PortalAsync(academy, await FacultyPortalTests.FacultyAsync(academy, "Other Teacher"));
        var staff = await academy.NewUserAsync("Staff");
        var accountant = await academy.NewUserAsync("Accountant");
        object Record(string start, string end, string? date = null, Guid? faculty = null) =>
            new { date = date ?? Today, startTime = start, endTime = end, facultyId = faculty, courseIds = new[] { course }, topic = "Photosynthesis" };

        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync("/api/lectures", Record("11:00", "10:00"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostAsJsonAsync("/api/lectures",
            new { date = Today, startTime = "10:00", endTime = "11:00", courseIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync("/api/lectures", Record("10:00", "11:00"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync($"/api/lectures?date={Today}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await portal.GetAsync($"/api/lectures?date={Today}")).StatusCode);

        // Staff record a lecture for a teacher and take its roll.
        var made = await staff.PostAsJsonAsync("/api/lectures", Record("10:00", "11:00", faculty: facultyId));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var id = (await made.ReadJsonAsync())["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await staff.PutAsJsonAsync($"/api/lectures/{id}/roll", Marks((asha, "Absent")))).StatusCode);
        var card = (await DayAsync(academy.Admin))["lectures"]!.AsArray().Single()!;
        Assert.True(card["byOffice"]!.GetValue<bool>());
        Assert.Equal(["Asha Rao"], card["absentees"]!.AsArray().Select(n => n!.GetValue<string>()));

        // Its own teacher may correct it; another teacher cannot even see it, nor can another academy.
        Assert.Equal(HttpStatusCode.OK, (await portal.PutAsJsonAsync($"/api/lectures/{id}/roll", Marks((asha, "Present")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherTeacher.GetAsync($"/api/lectures/{id}/roll")).StatusCode);
        var other = await factory.NewAcademyAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"/api/lectures/{id}/roll")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync($"/api/lectures/{id}/roll")).StatusCode);

        // Older than a week, only the office can change it.
        var old = AcademyClock.LocalDate(DateTime.UtcNow).AddDays(-LectureEndpoints.TeacherRollDays - 2).ToString("yyyy-MM-dd");
        var oldId = (await (await academy.Admin.PostAsJsonAsync("/api/lectures", Record("09:00", "10:00", old, facultyId))).ReadJsonAsync())["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.BadRequest, (await portal.PutAsJsonAsync($"/api/lectures/{oldId}/roll", Marks((asha, "Present")))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/lectures/{oldId}/roll", Marks((asha, "Present")))).StatusCode);
        Assert.Single((await DayAsync(academy.Admin, old))["lectures"]!.AsArray());

        // Office-recorded lectures can be deleted.
        Assert.Equal(HttpStatusCode.OK, (await staff.DeleteAsync($"/api/lectures/{id}")).StatusCode);
        Assert.Empty((await DayAsync(academy.Admin))["lectures"]!.AsArray());
    }

    [Fact]
    public async Task Students_absent_three_days_in_a_row_are_called_out()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync("Class 8");
        var asha = await academy.NewStudentAsync(course, name: "Asha Rao");
        var ravi = await academy.NewStudentAsync(course, name: "Ravi Kumar");
        var today = AcademyClock.LocalDate(DateTime.UtcNow);

        async Task LectureAsync(int daysAgo, string start, string ashaMark, string raviMark)
        {
            var made = await academy.Admin.PostAsJsonAsync("/api/lectures", new
            {
                date = today.AddDays(-daysAgo).ToString("yyyy-MM-dd"), startTime = start, endTime = start.Replace(":00", ":45"), courseIds = new[] { course }
            });
            Assert.Equal(HttpStatusCode.OK, made.StatusCode);
            var id = (await made.ReadJsonAsync())["id"]!.GetValue<Guid>();
            Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/lectures/{id}/roll", Marks((asha, ashaMark), (ravi, raviMark)))).StatusCode);
        }

        // Asha: absent the last three days. Ravi: absent two days, and present in one of two lectures the day before.
        await LectureAsync(3, "00:00", "Absent", "Absent");
        await LectureAsync(2, "00:00", "Absent", "Absent");
        await LectureAsync(2, "01:00", "Absent", "Late");
        await LectureAsync(1, "00:00", "Absent", "Absent");
        await LectureAsync(0, "00:00", "Absent", "Absent");

        var streaks = (await DayAsync(academy.Admin))["absentStreaks"]!.AsArray();
        var only = Assert.Single(streaks)!;
        Assert.Equal("Asha Rao", only["name"]!.GetValue<string>());
        Assert.Equal(4, only["days"]!.GetValue<int>());
        Assert.Equal(today.AddDays(-3).ToString("yyyy-MM-dd"), only["since"]!.GetValue<string>());

        // Looking at an earlier day only counts up to that day.
        Assert.Empty((await DayAsync(academy.Admin, today.AddDays(-2).ToString("yyyy-MM-dd")))["absentStreaks"]!.AsArray());
    }
}
