using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Academy.Api.Tests.Support;

namespace Academy.Api.Tests;

/// <summary>
/// Teaching studio rights per teacher (none by default, view only, create), the course library by subject and
/// chapter, who sees a deck (draft, teachers, students), each subject's slide format, and pictures on slides.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TeachingLibraryTests(AppFactory factory)
{
    private static async Task<Guid> TeacherAsync(TestAcademy academy, string name, Guid subject, string? access = null)
    {
        var response = await academy.Admin.PostAsJsonAsync("/api/faculty",
            new { fullName = name, payType = "Hourly", hourlyRate = 600, agreedPayout = 0, subjectIds = new[] { subject }, teachingAccess = access });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.ReadJsonAsync())["id"]!.GetValue<Guid>();
    }

    private static async Task SetAccessAsync(TestAcademy academy, Guid facultyId, Guid subject, string access)
    {
        var response = await academy.Admin.PutAsJsonAsync($"/api/faculty/{facultyId}",
            new { fullName = "Teacher", payType = "Hourly", hourlyRate = 600, agreedPayout = 0, subjectIds = new[] { subject }, teachingAccess = access });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> ChapterAsync(TestAcademy academy, Guid course, Guid subject, string title)
    {
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/syllabus", new { courseId = course, subjectId = subject, titles = new[] { title } })).StatusCode);
        var page = await academy.Admin.GetJsonAsync($"/api/syllabus?courseId={course}");
        return page["subjects"]!.AsArray().SelectMany(s => s!["chapters"]!.AsArray())
            .Single(c => c!["title"]!.GetValue<string>() == title)!["id"]!.GetValue<Guid>();
    }

    private async Task<HttpClient> StudentAsync(TestAcademy academy, Guid student)
    {
        var email = $"s-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{student}/login", new { email, password = "pass1" })).StatusCode);
        var browser = factory.NewBrowser();
        await browser.LoginAsync(academy.Code, email, "pass1");
        return browser;
    }

    private static async Task Share(HttpClient client, Guid deck, string visibility, params Guid[] courses) =>
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/teaching/decks/{deck}/publish",
            new { courseIds = courses, shareAnswers = false, visibility })).StatusCode);

    [Fact]
    public async Task Teachers_start_without_access_view_only_teachers_present_and_creators_change_only_their_own()
    {
        var academy = await factory.NewAcademyAsync();
        var physics = await academy.NewSubjectAsync("Physics");
        var english = await academy.NewSubjectAsync("English");
        var course = await academy.NewCourseWithSubjectsAsync("Class 11", physics, english);
        var chapter = await ChapterAsync(academy, course, physics, "Laws of motion");

        // A new teacher has no studio until the academy gives it.
        var iyerId = await TeacherAsync(academy, "Mr Iyer", physics);
        var iyer = await FacultyPortalTests.PortalAsync(academy, iyerId);
        var status = await iyer.GetJsonAsync("/api/teaching/status");
        Assert.Equal("None", status["access"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.GetAsync("/api/teaching/decks")).StatusCode);
        var faculty = (await academy.Admin.GetJsonAsync("/api/faculty")).AsArray().Single(f => f!["id"]!.GetValue<Guid>() == iyerId)!;
        Assert.Equal("None", faculty["teachingAccess"]!.GetValue<string>());

        // The admin makes the chapter's slides, linked to course, subject and chapter; the chapter names the deck.
        var made = await (await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            courseId = course, subjectId = physics, chapterId = chapter, notes = "Q1. State Newton's first law\nQ2. Find the force on 2 kg at 3 m/s²"
        })).ReadJsonAsync();
        var deck = made["deck"]!["id"]!.GetValue<Guid>();
        Assert.Equal("Laws of motion", made["deck"]!["title"]!.GetValue<string>());
        Assert.Equal("Physics", made["deck"]!["subject"]!.GetValue<string>());
        Assert.Equal("numericals", made["deck"]!["format"]!.GetValue<string>());
        Assert.Equal("Draft", made["deck"]!["visibility"]!.GetValue<string>());

        // View only: the draft is hidden; once shared with teachers it is in the library under its chapter.
        await SetAccessAsync(academy, iyerId, physics, "View");
        Assert.Empty((await iyer.GetJsonAsync("/api/teaching/decks")).AsArray());
        await Share(academy.Admin, deck, "Teachers", course);
        Assert.Single((await iyer.GetJsonAsync("/api/teaching/decks")).AsArray());
        var library = await iyer.GetJsonAsync($"/api/teaching/library?courseId={course}");
        var physicsNode = library["subjects"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Physics")!;
        Assert.Equal("numericals", physicsNode["format"]!.GetValue<string>());
        Assert.Equal(deck, physicsNode["chapters"]![0]!["decks"]![0]!["id"]!.GetValue<Guid>());
        Assert.False(physicsNode["chapters"]![0]!["decks"]![0]!["canEdit"]!.GetValue<bool>());

        // A view-only teacher can open and present it, but not change, copy or make slides.
        Assert.Equal(HttpStatusCode.OK, (await iyer.GetAsync($"/api/teaching/decks/{deck}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await iyer.PostAsJsonAsync($"/api/teaching/decks/{deck}/sessions", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.PutAsJsonAsync($"/api/teaching/decks/{deck}", new { title = "x", subject = "Physics", slides = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.PostAsync($"/api/teaching/decks/{deck}/duplicate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.PostAsJsonAsync("/api/teaching/decks", new { title = "Mine", subject = "Physics", notes = "Q1. a\nQ2. b" })).StatusCode);

        // A teacher of another subject does not see it.
        var khanId = await TeacherAsync(academy, "Ms Khan", english, "View");
        var khan = await FacultyPortalTests.PortalAsync(academy, khanId);
        Assert.Empty((await khan.GetJsonAsync("/api/teaching/decks")).AsArray());

        // With create access a teacher makes their own slides, copies the admin's, but cannot change the admin's.
        await SetAccessAsync(academy, iyerId, physics, "Create");
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.PutAsJsonAsync($"/api/teaching/decks/{deck}", new { title = "x", subject = "Physics", slides = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.PutAsJsonAsync($"/api/teaching/decks/{deck}/publish", new { courseIds = new[] { course }, shareAnswers = false, visibility = "Students" })).StatusCode);
        var copy = await (await iyer.PostAsync($"/api/teaching/decks/{deck}/duplicate", null)).ReadJsonAsync();
        Assert.True(copy["canEdit"]!.GetValue<bool>());
        Assert.Equal(chapter, copy["chapterId"]!.GetValue<Guid>());
        Assert.Equal("Draft", copy["visibility"]!.GetValue<string>());
        var own = await iyer.PostAsJsonAsync("/api/teaching/decks", new { title = "Friction", subject = "Physics", subjectId = physics, notes = "Q1. Define friction\nQ2. Find μ" });
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        // Taking access away again closes the studio.
        await SetAccessAsync(academy, iyerId, physics, "None");
        Assert.Equal(HttpStatusCode.Forbidden, (await iyer.GetAsync("/api/teaching/decks")).StatusCode);
    }

    [Fact]
    public async Task Students_see_only_decks_shared_with_them_grouped_by_chapter()
    {
        var academy = await factory.NewAcademyAsync();
        var biology = await academy.NewSubjectAsync("Biology");
        var course = await academy.NewCourseWithSubjectsAsync("Class 12", biology);
        var chapter = await ChapterAsync(academy, course, biology, "The cell");
        var student = await StudentAsync(academy, await academy.NewStudentAsync(course, 10000, "Asha Rao"));

        var deck = (await (await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            courseId = course, chapterId = chapter, notes = "Q1. Draw and label an animal cell\nQ2. What is a nucleus?"
        })).ReadJsonAsync())["deck"]!["id"]!.GetValue<Guid>();

        // Shared with teachers only: not study material yet.
        await Share(academy.Admin, deck, "Teachers", course);
        Assert.Empty((await student.GetJsonAsync("/api/me/student/notes")).AsArray());

        // Students need a course to see it.
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{deck}/publish",
            new { courseIds = Array.Empty<Guid>(), shareAnswers = false, visibility = "Students" })).StatusCode);
        await Share(academy.Admin, deck, "Students", course);
        var note = (await student.GetJsonAsync("/api/me/student/notes")).AsArray().Single()!;
        Assert.Equal("The cell", note["chapter"]!.GetValue<string>());
        Assert.Equal("Biology", note["subject"]!.GetValue<string>());
    }

    [Fact]
    public async Task Each_subject_has_a_slide_format_and_slides_can_carry_a_picture()
    {
        var academy = await factory.NewAcademyAsync();
        var english = await academy.NewSubjectAsync("English");
        var maths = await academy.NewSubjectAsync("Mathematics");
        var subjects = (await academy.Admin.GetJsonAsync("/api/subjects")).AsArray();
        Assert.Equal("theory", subjects.Single(s => s!["id"]!.GetValue<Guid>() == english)!["slideFormat"]!.GetValue<string>());
        Assert.Equal("numericals", subjects.Single(s => s!["id"]!.GetValue<Guid>() == maths)!["slideFormat"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync($"/api/subjects/{english}", new { name = "English", slideFormat = "poetry" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/subjects/{english}",
            new { name = "English", slideFormat = "theory", slideGuide = "End with a vocabulary slide." })).StatusCode);

        // Without AI, a theory subject's plain passages become key-point slides to read, not questions.
        var theory = await (await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            title = "Tenses", subjectId = english, useAi = false,
            notes = "The simple present tense shows habits and facts.\n\nThe present continuous tense shows actions happening now."
        })).ReadJsonAsync();
        Assert.All(theory["deck"]!["slides"]!.AsArray(), s => Assert.Equal("points", s!["type"]!.GetValue<string>()));

        // A picture on a slide is kept; anything that is not a picture is dropped.
        var id = theory["deck"]!["id"]!.GetValue<Guid>();
        const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
        var saved = await (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", new
        {
            title = "Tenses", subject = "English", subjectId = english,
            slides = new object[]
            {
                new { type = "diagram", question = "Label the timeline", answer = "", space = "large", image = png },
                new { type = "points", question = "• one\n• two", answer = "", space = "small", image = "javascript:alert(1)" },
            }
        })).ReadJsonAsync();
        Assert.Equal(png, saved["slides"]![0]!["image"]!.GetValue<string>());
        Assert.Null(saved["slides"]![1]!["image"]);
    }
}
