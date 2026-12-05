using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Tests.Support;

namespace Academy.Api.Tests;

/// <summary>The search box in the top bar: what it finds, and that it never shows more than the screens would.</summary>
[Collection(AppCollection.Name)]
public sealed class SearchTests(AppFactory factory)
{
    private static async Task<JsonArray> GroupsAsync(HttpClient client, string q, string path = "/api/search") =>
        (await client.GetJsonAsync($"{path}?q={Uri.EscapeDataString(q)}"))["groups"]!.AsArray();

    private static JsonArray? Items(JsonArray groups, string key) =>
        groups.FirstOrDefault(g => g!["key"]!.GetValue<string>() == key)?["items"]!.AsArray();

    private static string Unique(string name) => $"{name} {Guid.NewGuid().ToString("N")[..6]}";

    [Fact]
    public async Task Finds_students_payments_faculty_and_expenses_by_what_people_type()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync("Search Course");
        var name = Unique("Meera Kulkarni");
        var studentId = await academy.NewStudentAsync(course, name: name);
        var paid = await academy.PayAsync(studentId, 1500);
        Assert.Equal(HttpStatusCode.Created, paid.StatusCode);
        var receipt = (await paid.ReadJsonAsync())["receipt"]!.GetValue<string>();
        await academy.Admin.PostAsJsonAsync("/api/faculty", new { fullName = "Vikram Joshi", agreedPayout = 1000 });
        await academy.Admin.PostAsJsonAsync("/api/expenses", new { title = "Projector repair", amount = 900, category = "Repairs", method = "Cash" });

        var students = Items(await GroupsAsync(academy.Admin, "meera kul"), "students")!;
        var student = Assert.Single(students)!;
        Assert.Equal(name, student["title"]!.GetValue<string>());
        Assert.Equal($"/app/students?open={studentId}", student["url"]!.GetValue<string>());

        var byReceipt = Items(await GroupsAsync(academy.Admin, receipt.ToLowerInvariant()), "payments")!;
        Assert.Contains(receipt, Assert.Single(byReceipt)!["title"]!.GetValue<string>());
        // The number without the RCP- prefix works too.
        Assert.Single(Items(await GroupsAsync(academy.Admin, receipt.Replace("RCP-", "")), "payments")!);
        // The student's name finds their payments too.
        Assert.NotNull(Items(await GroupsAsync(academy.Admin, name), "payments"));

        Assert.Equal("/app/faculty?q=Vikram%20Joshi", Items(await GroupsAsync(academy.Admin, "vikram"), "faculty")![0]!["url"]!.GetValue<string>());
        Assert.Single(Items(await GroupsAsync(academy.Admin, "projector"), "expenses")!);

        // One letter is not searched; nothing matching gives no groups.
        Assert.Empty(await GroupsAsync(academy.Admin, "m"));
        Assert.Empty(await GroupsAsync(academy.Admin, "zzqqxx"));
    }

    [Fact]
    public async Task Each_role_only_finds_what_its_screens_show()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync("Role Course");
        var word = Guid.NewGuid().ToString("N")[..8];
        var studentId = await academy.NewStudentAsync(course, name: $"Student {word}");
        await academy.PayAsync(studentId, 500);
        await academy.Admin.PostAsJsonAsync("/api/faculty", new { fullName = $"Faculty {word}", agreedPayout = 1000 });
        await academy.Admin.PostAsJsonAsync("/api/expenses", new { title = $"Expense {word}", amount = 100, category = "Other", method = "Cash" });

        // Front desk: students and payments, but no faculty or expenses.
        var staff = await GroupsAsync(await academy.NewUserAsync(Roles.Staff), word);
        Assert.NotNull(Items(staff, "students"));
        Assert.NotNull(Items(staff, "payments"));
        Assert.Null(Items(staff, "faculty"));
        Assert.Null(Items(staff, "expenses"));

        // Accountant: money and people, but no admissions or tests.
        var accountant = await GroupsAsync(await academy.NewUserAsync(Roles.Accountant), word);
        Assert.NotNull(Items(accountant, "expenses"));
        Assert.NotNull(Items(accountant, "faculty"));
        Assert.Null(Items(accountant, "admissions"));
    }

    [Fact]
    public async Task One_academy_never_finds_another_academys_records()
    {
        var first = await factory.NewAcademyAsync();
        var second = await factory.NewAcademyAsync();
        var name = Unique("Private Pupil");
        await first.NewStudentAsync(await first.NewCourseAsync("Private Course"), name: name);

        Assert.NotNull(Items(await GroupsAsync(first.Admin, name), "students"));
        Assert.Empty(await GroupsAsync(second.Admin, name));
    }

    [Fact]
    public async Task The_owner_searches_academies_and_academies_cannot_use_that_search()
    {
        var academy = await factory.NewAcademyAsync();
        var owner = await factory.OwnerAsync();

        var found = Items(await GroupsAsync(owner, academy.Code, "/api/platform/search"), "academies")!;
        Assert.Contains(found, a => a!["url"]!.GetValue<string>() == $"/platform/academies/{academy.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, (await academy.Admin.GetAsync($"/api/platform/search?q={academy.Code}")).StatusCode);
    }
}
