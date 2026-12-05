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
            var headers = context.Request.Headers;
            if (TryClientIp(headers, expected, out var address))
            {
                context.Connection.RemoteIpAddress = address;
                // The website's own address, so the cross-site check compares the browser's Origin with it, not Render's.
                if (TryWebsiteHost(headers, out var host)) context.Request.Host = host;
            }
            headers.Remove(KeyHeader);
            headers.Remove(ClientIpHeader);
            return next(context);
        });
    }

    /// <summary>The website address the proxy sends in X-Forwarded-Host; only read once the secret has matched.</summary>
    public static bool TryWebsiteHost(IHeaderDictionary headers, out HostString host)
    {
        host = default;
        var value = headers["X-Forwarded-Host"].ToString().Trim();
        if (value.Length == 0 || value.Contains(',') || !Uri.TryCreate($"https://{value}/", UriKind.Absolute, out var uri)
            || uri.Authority.Length == 0 || !string.Equals(uri.Authority, value, StringComparison.OrdinalIgnoreCase)) return false;
        host = new HostString(value);
        return true;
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
