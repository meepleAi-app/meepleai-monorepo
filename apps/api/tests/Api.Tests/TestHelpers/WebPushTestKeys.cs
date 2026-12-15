using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using WebPush;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #5384 — keys a push send needs to reach the network: the server's VAPID pair, and the browser's P-256 public key and
/// auth secret, as a real <c>PushSubscription</c> carries them. Without them WebPush throws before any request, and a
/// test about where the request goes would pass for nothing.
/// </summary>
internal static class WebPushTestKeys
{
    /// <summary>A configuration with a fresh VAPID pair, as <c>PushNotificationService</c> reads it.</summary>
    public static IConfiguration ConfigurationWithVapid()
    {
        var vapid = VapidHelper.GenerateVapidKeys();
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Push:VapidPublicKey"] = vapid.PublicKey,
                ["Push:VapidPrivateKey"] = vapid.PrivateKey,
                ["Push:VapidSubject"] = "mailto:tests@example.com",
            })
            .Build();
    }

    /// <summary>A configuration with no VAPID keys: the service sends nothing.</summary>
    public static IConfiguration ConfigurationWithoutVapid() => new ConfigurationBuilder().Build();

    /// <summary>The browser's keys: an uncompressed P-256 public key and a 16-byte auth secret, base64url.</summary>
    public static (string P256dh, string Auth) BrowserKeys()
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = ecdh.ExportParameters(includePrivateParameters: false).Q;
        var uncompressed = new byte[65];
        uncompressed[0] = 0x04;
        point.X!.CopyTo(uncompressed, 1);
        point.Y!.CopyTo(uncompressed, 33);
        return (Base64Url(uncompressed), Base64Url(RandomNumberGenerator.GetBytes(16)));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
