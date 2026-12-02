using System.Security.Claims;
using Fitab.Contracts;
using Fitab.Core.Models;
using Fitab.Server.Api.Sicurezza;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fitab.Server.Api.Endpoint;

/// <summary>Accesso, sessione e area personale.</summary>
public static class EndpointAccount
{
    public const string PoliticaAccesso = "accesso";

    public static RouteGroupBuilder MapEndpointAccount(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").RequireRateLimiting(PoliticaAccesso);

        auth.MapPost("/accesso", async (
            [FromBody] RichiestaAccesso richiesta, HttpContext ctx,
            ServizioSessioni sessioni, IHostEnvironment env, CancellationToken ct) =>
        {
            var esito = await sessioni.AccediAsync(richiesta, ctx.Connection.RemoteIpAddress?.ToString(), ct);
            return esito.Esito switch
            {
                EsitoAccesso.Riuscito => Rispondi(ctx, esito, env),
                EsitoAccesso.TroppiTentativi => Problema(StatusCodes.Status429TooManyRequests,
                    Percorsi.Problemi.TroppiTentativi, "Troppi tentativi. Riprova fra qualche minuto."),
                _ => Problema(StatusCodes.Status401Unauthorized,
                    Percorsi.Problemi.CredenzialiNonValide, "Tessera o codice fiscale non validi.")
            };
        });

        auth.MapPost("/rinnovo", async (
            [FromBody] RichiestaRinnovo? richiesta, HttpContext ctx,
            ServizioSessioni sessioni, IHostEnvironment env, CancellationToken ct) =>
        {
            var (token, dispositivo) = TokenDaRichiesta(ctx, richiesta?.TokenRinnovo);
            var esito = await sessioni.RinnovaAsync(token, dispositivo, ct);
            if (esito is null)
            {
                CancellaCookie(ctx, env);
                return Results.Unauthorized();
            }

            return Rispondi(ctx, esito, env);
        });

        auth.MapPost("/uscita", async (
            [FromBody] RichiestaRinnovo? richiesta, HttpContext ctx,
            ServizioSessioni sessioni, IHostEnvironment env, CancellationToken ct) =>
        {
            var (token, _) = TokenDaRichiesta(ctx, richiesta?.TokenRinnovo);
            await sessioni.EsciAsync(token, ct);
            CancellaCookie(ctx, env);
            return Results.NoContent();
        });

        var me = api.MapGroup("/me").RequireAuthorization();

        me.MapGet("/", async (ClaimsPrincipal user, IDbContextFactory<FitabDb> fabbrica, CancellationToken ct) =>
        {
            var utente = await UtenteAsync(user, fabbrica, ct);
            return utente is null ? Results.Unauthorized() : Results.Ok(ServizioSessioni.Profilo(utente));
        });

        me.MapGet("/posizione", async (
            ClaimsPrincipal user, HttpContext ctx, IDbContextFactory<FitabDb> fabbrica,
            FonteFitab fonte, CifraturaDatiPersonali cifratura, TimeProvider tempo, CancellationToken ct) =>
        {
            var utente = await UtenteAsync(user, fabbrica, ct);
            if (utente is null) return Results.Unauthorized();

            if (HaConsenso(utente))
            {
                var dato = await DatoPersonaleAsync(utente, "posizione", fabbrica, tempo, ct, c =>
                    fonte.ChiamaAsync(Corsia.Veloce, (a, t) =>
                        a.GetMiaPosizioneAsync(utente.Tessera, cifratura.DecifraCodiceFiscale(utente.CodiceFiscaleCifrato!), t), c));
                if (dato is not null) return Risposte.Oggetto(ctx, dato);
            }

            // Senza consenso (o con FITAB giu'): la posizione si legge dalla classifica
            // nazionale che teniamo noi. Mancano solo i confronti con l'anno prima.
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var voce = await db.VociClassifica.AsNoTracking()
                .Where(v => v.Tipo == 1 && v.Tessera == utente.Tessera)
                .FirstOrDefaultAsync(ct);

            MiaPosizione? posizione = voce is null ? null : new MiaPosizione
            {
                Tessera = utente.Tessera,
                Nominativo = utente.Nominativo,
                Circolo = voce.Circolo,
                Anno = Politiche.OggiItalia(tempo).Year,
                Posizione = voce.Posizione,
                Punti = voce.Punti
            };
            return Risposte.Oggetto(ctx, posizione);
        });

        // Il torneo live di oggi in cui gioca: la home lo mette in cima. Non serve il
        // consenso, basta la tessera (FITAB marca la coppia solo con quella).
        me.MapGet("/live", async (
            ClaimsPrincipal user, HttpContext ctx, IDbContextFactory<FitabDb> fabbrica,
            RicercaMiaSerata ricerca, CancellationToken ct) =>
        {
            var utente = await UtenteAsync(user, fabbrica, ct);
            if (utente is null) return Results.Unauthorized();

            var serata = await ricerca.CercaAsync(utente, ct);
            ctx.Response.Headers.CacheControl = "no-store";
            return serata is null ? Results.NoContent() : Results.Ok(serata);
        });

        me.MapGet("/punteggi", async (
            int? anno, ClaimsPrincipal user, HttpContext ctx, IDbContextFactory<FitabDb> fabbrica,
            FonteFitab fonte, CifraturaDatiPersonali cifratura, TimeProvider tempo, CancellationToken ct) =>
        {
            var utente = await UtenteAsync(user, fabbrica, ct);
            if (utente is null) return Results.Unauthorized();

            var a_ = anno ?? Politiche.OggiItalia(tempo).Year;
            if (a_ is < 2000 or > 2100) return Results.BadRequest();

            if (!HaConsenso(utente))
                return Problema(StatusCodes.Status403Forbidden, Percorsi.Problemi.ConsensoRichiesto,
                    "Per vedere i punteggi serve il consenso alla conservazione del codice fiscale.");

            var dato = await DatoPersonaleAsync(utente, $"punteggi:{a_}", fabbrica, tempo, ct, c =>
                fonte.ChiamaAsync(Corsia.Veloce, (a, t) =>
                    a.GetPunteggiAsync(utente.Tessera, cifratura.DecifraCodiceFiscale(utente.CodiceFiscaleCifrato!), a_, t), c));

            return dato is null
                ? Problema(StatusCodes.Status503ServiceUnavailable, Percorsi.Problemi.FonteNonDisponibile,
                    "FITAB non risponde, riprova fra poco.")
                : Risposte.Oggetto(ctx, dato);
        });

        me.MapPut("/consenso", async (
            [FromBody] RichiestaConsenso richiesta, ClaimsPrincipal user, HttpContext ctx,
            IDbContextFactory<FitabDb> fabbrica, ServizioSessioni sessioni,
            CifraturaDatiPersonali cifratura, TimeProvider tempo, CancellationToken ct) =>
        {
            var tessera = user.FindFirstValue(Rivendicazioni.Tessera)!;
            var cf = ServizioSessioni.Normalizza(richiesta.CodiceFiscale);
            var origine = sessioni.HashOrigine(ctx.Connection.RemoteIpAddress?.ToString());

            if (cf.Length != 16 || !cf.All(char.IsAsciiLetterOrDigit))
                return Problema(StatusCodes.Status400BadRequest, Percorsi.Problemi.CredenzialiNonValide,
                    "Il codice fiscale deve essere di 16 caratteri.");

            if (await sessioni.BloccatoAsync(tessera, origine, ct))
                return Problema(StatusCodes.Status429TooManyRequests, Percorsi.Problemi.TroppiTentativi,
                    "Troppi tentativi. Riprova fra qualche minuto.");

            // Il codice fiscale si conserva solo dopo averlo verificato con FITAB:
            // non salviamo un dato personale che potrebbe essere di qualcun altro.
            var verificato = await sessioni.VerificaPressoFitabAsync(tessera, cf, ct);
            await sessioni.RegistraTentativoAsync(tessera, origine, verificato is not null, ct);
            if (verificato is null)
                return Problema(StatusCodes.Status400BadRequest, Percorsi.Problemi.CredenzialiNonValide,
                    "Il codice fiscale non corrisponde alla tessera.");

            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var utente = await db.Utenti.FirstOrDefaultAsync(u => u.Tessera == tessera, ct);
            if (utente is null) return Results.Unauthorized();

            utente.CodiceFiscaleCifrato = cifratura.CifraCodiceFiscale(cf);
            utente.ConsensoVersione = Consenso.VersioneCorrente;
            utente.ConsensoIl = tempo.GetUtcNow();
            await db.SaveChangesAsync(ct);

            return Results.Ok(ServizioSessioni.Profilo(utente));
        });

        me.MapDelete("/consenso", async (
            ClaimsPrincipal user, IDbContextFactory<FitabDb> fabbrica, CancellationToken ct) =>
        {
            var id = IdUtente(user);
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var utente = await db.Utenti.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (utente is null) return Results.Unauthorized();

            ServizioSessioni.RevocaConsenso(db, utente);
            await db.SaveChangesAsync(ct);
            return Results.Ok(ServizioSessioni.Profilo(utente));
        });

        // Cancellazione dell'account: utente, sessioni e dati personali (a cascata).
        me.MapDelete("/", async (
            ClaimsPrincipal user, HttpContext ctx, IHostEnvironment env,
            IDbContextFactory<FitabDb> fabbrica, CancellationToken ct) =>
        {
            var id = IdUtente(user);
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            await db.Utenti.Where(u => u.Id == id).ExecuteDeleteAsync(ct);
            CancellaCookie(ctx, env);
            return Results.NoContent();
        });

        return api;
    }

    // --- Supporto ---------------------------------------------------------------

    private static int IdUtente(ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue("sub"), out var id) ? id : 0;

    private static async Task<Utente?> UtenteAsync(
        ClaimsPrincipal user, IDbContextFactory<FitabDb> fabbrica, CancellationToken ct)
    {
        var id = IdUtente(user);
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        return await db.Utenti.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
    }

    private static bool HaConsenso(Utente u) =>
        u.CodiceFiscaleCifrato is not null && u.ConsensoVersione == Consenso.VersioneCorrente;

    /// <summary>Dato personale dalla copia salvata (6 ore) o da FITAB; null se non disponibile.</summary>
    private static async Task<T?> DatoPersonaleAsync<T>(
        Utente utente, string chiave, IDbContextFactory<FitabDb> fabbrica, TimeProvider tempo,
        CancellationToken ct, Func<CancellationToken, Task<T>> scarica)
    {
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var riga = await db.DatiPersonali.FindAsync([utente.Id, chiave], ct);
        var ora = tempo.GetUtcNow();

        if (riga is not null && ora - riga.AggiornatoIl < TimeSpan.FromHours(6))
            return System.Text.Json.JsonSerializer.Deserialize<T>(riga.Json, Archivio.Json);

        try
        {
            var valore = await scarica(ct);
            var json = System.Text.Json.JsonSerializer.Serialize(valore, Archivio.Json);
            if (riga is null)
                db.DatiPersonali.Add(new DatoPersonale { UtenteId = utente.Id, Chiave = chiave, Json = json, AggiornatoIl = ora });
            else
            {
                riga.Json = json;
                riga.AggiornatoIl = ora;
            }

            await db.SaveChangesAsync(ct);
            return valore;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return riga is null ? default : System.Text.Json.JsonSerializer.Deserialize<T>(riga.Json, Archivio.Json);
        }
    }

    private static (string? Token, string Dispositivo) TokenDaRichiesta(HttpContext ctx, string? dalCorpo) =>
        !string.IsNullOrEmpty(dalCorpo)
            ? (dalCorpo, TipoDispositivo.App)
            : (ctx.Request.Cookies[OpzioniWeb.NomeCookie], TipoDispositivo.Web);

    private static IResult Rispondi(HttpContext ctx, RisultatoAccesso esito, IHostEnvironment env)
    {
        var sessione = esito.Sessione!;
        if (sessione.TokenRinnovo is null && esito.TokenRinnovo is not null)
        {
            // Web: token di rinnovo solo nel cookie. HttpOnly = JavaScript non lo legge,
            // SameSite=Strict = non parte da siti terzi, Path = viaggia solo verso /auth.
            ctx.Response.Cookies.Append(OpzioniWeb.NomeCookie, esito.TokenRinnovo, OpzioniCookie(env, sessione.ScadeIl.AddDays(60)));
        }

        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Ok(sessione);
    }

    private static CookieOptions OpzioniCookie(IHostEnvironment env, DateTimeOffset? scade) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = Percorsi.Base + "/auth",
        Expires = scade,
        IsEssential = true
    };

    private static void CancellaCookie(HttpContext ctx, IHostEnvironment env) =>
        ctx.Response.Cookies.Delete(OpzioniWeb.NomeCookie, OpzioniCookie(env, null));

    private static IResult Problema(int stato, string tipo, string titolo) =>
        Results.Problem(statusCode: stato, type: tipo, title: titolo);
}
