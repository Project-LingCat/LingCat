using System.Security.Cryptography;

using LingCat.Protocol;

namespace LingCat.Server.Transport;

internal static class ServerDiscoveryEndpoints
{
    public static void MapServerDiscovery(this WebApplication app, string publicBasePath)
    {
        var key = ConfiguredAccounts.ReadKey(app.Configuration["Transport:PrivateKey"], "Transport:PrivateKey");
        ServerDiscoveryDocument document;
        try
        {
            document = new(1, Convert.ToBase64String(HttpNoiseProtocol.DerivePublicKey(key)), publicBasePath);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        app.MapGet(ServerDiscovery.WellKnownPath, GetDocument);
        app.MapGet("/" + ServerDiscovery.DirectPath, GetDocument);

        IResult GetDocument(HttpContext context)
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(document);
        }
    }
}
