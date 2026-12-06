using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Academy.Api.Features;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Tests;

public sealed class AcademyWebsiteRuleTests
{
    [Theory]
    [InlineData("", true, "")]
    [InlineData("gravitoacademy.com", true, "https://gravitoacademy.com")]
    [InlineData("https://gravitoacademy.com/", true, "https://gravitoacademy.com")]
    [InlineData("http://www.gravito.in/home", true, "http://www.gravito.in/home")]
    [InlineData("javascript:alert(1)", false, "")]
    [InlineData("ftp://gravito.com", false, "")]
    [InlineData("https://localhost", false, "")]
    [InlineData("https://user:pass@gravito.com", false, "")]
    [InlineData("gravito academy.com", false, "")]
    public void Only_a_real_web_address_is_kept(string given, bool ok, string saved)
    {
        Assert.Equal(ok, BrandingStore.TryCleanWebsite(given, out var website));
        Assert.Equal(saved, website);
    }

    [Fact]
    public void Sign_in_goes_to_the_website_when_there_is_one_else_the_academys_login_link()
    {
        Assert.Equal("https://ojas.test/login/gravito", AccountEmails.SignInUrl("https://ojas.test/", "gravito", ""));
        Assert.Equal("https://gravito.com", AccountEmails.SignInUrl("https://ojas.test", "gravito", "https://gravito.com"));
    }
}

/// <summary>The academy's own website: who may set it, and that account emails send people there to sign in.</summary>
[Collection(AppCollection.Name)]
public sealed class AcademyWebsiteTests(AppFactory factory)
{
    private Task<string> LastEmailAsync(string to, string category) => factory.WithDbAsync(db =>
        db.EmailMessages.IgnoreQueryFilters().Where(m => m.ToAddress == to && m.Category == category)
            .OrderByDescending(m => m.CreatedAtUtc).Select(m => m.Body).FirstAsync());

    private static async Task<string> NewStaffAsync(TestAcademy academy)
    {
        var email = $"desk-{Guid.NewGuid():N}@{academy.Code}.test";
        var created = await academy.Admin.PostAsJsonAsync("/api/users", new { displayName = "Desk", email, role = Roles.Staff, password = AppFactory.Password });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return email;
    }

    [Fact]
    public async Task Account_emails_send_people_to_the_academys_website_once_it_is_saved()
    {
        var academy = await factory.NewAcademyAsync();

        // No website yet: the academy's own login link, with the code in it.
        var before = await LastEmailAsync(await NewStaffAsync(academy), "Welcome");
        Assert.Contains($"/login/{academy.Code}", before);

        var saved = await academy.Admin.PutAsJsonAsync("/api/branding/website", new { url = "gravito-test.com" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("https://gravito-test.com", (await academy.Admin.GetJsonAsync("/api/branding"))["websiteUrl"]!.GetValue<string>());

        var after = await LastEmailAsync(await NewStaffAsync(academy), "Welcome");
        Assert.Contains("Sign in from your academy's website: https://gravito-test.com (click Login there)", after);
        Assert.DoesNotContain("/login/", after);

        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync("/api/branding/website", new { url = "javascript:alert(1)" })).StatusCode);
    }

    [Fact]
    public async Task The_owner_can_set_an_academys_website_and_staff_without_profile_rights_cannot()
    {
        var academy = await factory.NewAcademyAsync();
        var owner = await factory.OwnerAsync();

        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsJsonAsync($"/api/platform/tenants/{academy.Id}/branding/website", new { url = "https://owner-set.example.com" })).StatusCode);
        Assert.Equal("https://owner-set.example.com",
            (await owner.GetJsonAsync($"/api/platform/tenants/{academy.Id}/branding"))["websiteUrl"]!.GetValue<string>());

        var staff = await academy.NewUserAsync(Roles.Staff);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync("/api/branding/website", new { url = "https://evil.example.com" })).StatusCode);
    }

    [Fact]
    public async Task After_a_password_reset_people_are_sent_to_the_academys_website()
    {
        var academy = await factory.NewAcademyAsync();
        await academy.Admin.PutAsJsonAsync("/api/branding/website", new { url = "https://reset-site.example.com" });
        var email = $"admin@{academy.Code}.test";
        var browser = factory.NewBrowser();
        await browser.PostAsJsonAsync("/api/auth/forgot-password", new { academyCode = academy.Code, email });
        var token = Regex.Match(await LastEmailAsync(email, "PasswordReset"), @"token=([0-9A-F]+)").Groups[1].Value;

        var reset = await browser.PostAsJsonAsync("/api/auth/reset-password", new { token, password = "a-brand-new-password" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal("https://reset-site.example.com", (await reset.ReadJsonAsync())["signInUrl"]!.GetValue<string>());
    }
}
