using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Academy.Api.Infrastructure.Web;

/// <summary>
/// The website can be served from Cloudflare Pages, whose small function passes every <c>/api</c> call on to this
/// server. Seen from here, all those calls come from Cloudflare, so sign-in rate limits and audit addresses would
/// lump every visitor together. The function sends the visitor's real address with a shared secret; only when the
/// secret matches is that address used. Without <c>Proxy:SharedKey</c> configured nothing changes.
/// </summary>
public static class FrontendProxy
{
    public const string KeyHeader = "X-Ojas-Proxy-Key";
    public const string ClientIpHeader = "X-Ojas-Client-IP";

    public static void UseFrontendProxy(this WebApplication app)
    {
        var key = app.Configuration["Proxy:SharedKey"];
        if (string.IsNullOrWhiteSpace(key)) return;
        var expected = Encoding.UTF8.GetBytes(key);

        app.Use((context, next) =>
        {
            if (TryClientIp(context.Request.Headers, expected, out var address)) context.Connection.RemoteIpAddress = address;
            context.Request.Headers.Remove(KeyHeader);
            context.Request.Headers.Remove(ClientIpHeader);
            return next(context);
        });
    }

    /// <summary>The visitor's address, when the request carries the right secret and a valid address.</summary>
    public static bool TryClientIp(IHeaderDictionary headers, byte[] expectedKey, out IPAddress? address)
    {
        address = null;
        var given = Encoding.UTF8.GetBytes(headers[KeyHeader].ToString());
        return CryptographicOperations.FixedTimeEquals(given, expectedKey)
            && IPAddress.TryParse(headers[ClientIpHeader].ToString(), out address);
    }
}
