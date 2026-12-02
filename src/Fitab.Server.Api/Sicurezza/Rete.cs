using System.Net;

namespace Fitab.Server.Api.Sicurezza;

/// <summary>
/// Proxy fidati davanti all'API (Cloudflare). Solo se la richiesta arriva davvero da
/// uno di loro si crede all'header <c>CF-Connecting-IP</c>: altrimenti chiunque
/// potrebbe falsificare il proprio IP e aggirare i limiti di frequenza.
/// </summary>
public sealed class OpzioniRete
{
    /// <summary>Reti dei proxy fidati in notazione CIDR (default: intervalli pubblicati da Cloudflare).</summary>
    public string[] ProxyFidati { get; set; } = [];

    /// <summary>Reti interne ammesse a /health/ready.</summary>
    public string[] RetiInterne { get; set; } = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"];
}

public static class Rete
{
    public static IReadOnlyList<IPNetwork> Reti(IEnumerable<string> cidr) =>
        cidr.Select(c => IPNetwork.Parse(c.Trim())).ToList();

    public static bool In(IPAddress? ip, IReadOnlyList<IPNetwork> reti)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return reti.Any(r => r.Contains(ip));
    }

    /// <summary>Sostituisce l'IP remoto con quello del client reale, se il mittente e' un proxy fidato.</summary>
    public static IApplicationBuilder UseIpReale(this IApplicationBuilder app, OpzioniRete opzioni)
    {
        var proxy = Reti(opzioni.ProxyFidati);
        return app.Use(async (ctx, next) =>
        {
            if (proxy.Count > 0 && In(ctx.Connection.RemoteIpAddress, proxy)
                && IPAddress.TryParse(ctx.Request.Headers["CF-Connecting-IP"].ToString(), out var reale))
            {
                ctx.Connection.RemoteIpAddress = reale;
            }

            await next();
        });
    }

    /// <summary>Header di sicurezza per un'API che restituisce solo JSON e PDF.</summary>
    public static IApplicationBuilder UseIntestazioniSicurezza(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h["X-Content-Type-Options"] = "nosniff";
                h["Referrer-Policy"] = "no-referrer";
                h["X-Frame-Options"] = "DENY";
                h["Cross-Origin-Resource-Policy"] = "same-site";
                h.Remove("Server");
                h.Remove("X-Powered-By");

                // I PDF si aprono nel visualizzatore del browser: una CSP "none" lo bloccherebbe.
                if (!ctx.Request.Path.StartsWithSegments("/api/v1/allegati"))
                    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";

                return Task.CompletedTask;
            });

            await next();
        });
}
