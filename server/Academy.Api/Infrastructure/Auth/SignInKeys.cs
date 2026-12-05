using System.Xml.Linq;
using Academy.Api.Data;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Infrastructure.Auth;

/// <summary>One key the server signs sign-in cookies with, as the XML ASP.NET Core writes.</summary>
public sealed class SignInKey
{
    public int Id { get; set; }
    public string FriendlyName { get; set; } = "";
    public string Xml { get; set; } = "";
}

/// <summary>
/// Keeps the cookie signing keys in Postgres. Without it each start makes new keys, so every restart or deploy
/// (and every wake-up on a host that sleeps) signs everyone out. The keys are not encrypted here: the database is
/// private, and whoever can read it can read everything the keys protect anyway.
/// </summary>
public sealed class DbSignInKeyRepository(IServiceScopeFactory scopes) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        return db.SignInKeys.AsNoTracking().OrderBy(k => k.Id).Select(k => k.Xml).ToList().Select(XElement.Parse).ToList();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcademyDbContext>();
        db.SignInKeys.Add(new SignInKey { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) });
        db.SaveChanges();
    }
}
