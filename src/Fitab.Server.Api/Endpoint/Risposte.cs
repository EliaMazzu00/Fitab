using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;

namespace Fitab.Server.Api.Endpoint;

/// <summary>
/// Risposte JSON con ETag: se il client ha gia' la versione corrente riceve un 304
/// vuoto. Per i documenti l'ETag e' l'hash gia' calcolato dal worker, quindi la
/// verifica non costa nulla.
/// </summary>
public static class Risposte
{
    private const string TipoJson = "application/json; charset=utf-8";

    /// <summary>Documento cosi' come sta in archivio: nessuna deserializzazione.</summary>
    public static IResult Documento(HttpContext ctx, Documento doc) =>
        ConEtag(ctx, Convert.ToHexString(doc.Hash, 0, 16), doc.VerificatoIl, doc.Json);

    /// <summary>Valore calcolato dall'API (filtri, unioni, dati personali).</summary>
    public static IResult Oggetto<T>(HttpContext ctx, T valore, DateTimeOffset? verificatoIl = null)
    {
        var json = JsonSerializer.Serialize(valore, Archivio.Json);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)), 0, 16);
        return ConEtag(ctx, hash, verificatoIl, json);
    }

    private static IResult ConEtag(HttpContext ctx, string hash, DateTimeOffset? verificatoIl, string json)
    {
        var etag = $"\"{hash}\"";
        var h = ctx.Response.Headers;
        h.ETag = etag;

        // "no-cache" non vuol dire "non salvare": vuol dire "chiedi sempre se e' cambiato".
        // Col 304 la domanda costa pochi byte.
        h.CacheControl = "no-cache";
        if (verificatoIl is not null) h["X-Fitab-Verificato"] = verificatoIl.Value.ToString("O");

        if (ctx.Request.Headers.IfNoneMatch
            .SelectMany(v => (v ?? "").Split(','))
            .Any(v => v.Trim() == etag))
            return Results.StatusCode(StatusCodes.Status304NotModified);

        return Results.Text(json, TipoJson);
    }
}
