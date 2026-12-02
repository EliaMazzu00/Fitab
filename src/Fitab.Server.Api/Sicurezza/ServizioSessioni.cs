using System.Security.Cryptography;
using System.Text;
using Fitab.Contracts;
using Fitab.Core.Models;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fitab.Server.Api.Sicurezza;

public enum EsitoAccesso { Riuscito, CredenzialiNonValide, TroppiTentativi }

public sealed record RisultatoAccesso(EsitoAccesso Esito, RispostaSessione? Sessione = null, string? TokenRinnovo = null);

/// <summary>
/// Accesso, rinnovo e uscita.
/// <para>
/// Le credenziali FITAB (tessera + codice fiscale) si verificano una sola volta,
/// all'accesso, chiedendo a FITAB stessa. Da li' in poi il client usa i nostri token:
/// il codice fiscale non viaggia piu' e, senza consenso, non viene nemmeno salvato.
/// </para>
/// </summary>
public sealed class ServizioSessioni(
    IDbContextFactory<FitabDb> fabbrica,
    FonteFitab fonte,
    ServizioToken token,
    CifraturaDatiPersonali cifratura,
    IOptions<OpzioniToken> opzioniToken,
    IOptions<OpzioniAccesso> opzioniAccesso,
    TimeProvider tempo,
    ILogger<ServizioSessioni> log)
{
    /// <summary>Due rinnovi con lo stesso token entro questa finestra non sono un furto, ma due schede.</summary>
    private static readonly TimeSpan TolleranzaRinnovo = TimeSpan.FromSeconds(30);

    public static string Normalizza(string? s) => (s ?? "").Trim().ToUpperInvariant();

    public string HashOrigine(string? ip)
    {
        var sale = opzioniAccesso.Value.SaleOrigine;
        var dati = Encoding.UTF8.GetBytes($"{sale}|{ip ?? "?"}");
        return Convert.ToHexString(SHA256.HashData(dati));
    }

    /// <summary>Vero se tessera o origine hanno superato i tentativi falliti ammessi.</summary>
    public async Task<bool> BloccatoAsync(string tessera, string origine, CancellationToken ct)
    {
        var o = opzioniAccesso.Value;
        var da = tempo.GetUtcNow() - o.Finestra;
        await using var db = await fabbrica.CreateDbContextAsync(ct);

        var perTessera = await db.TentativiAccesso
            .CountAsync(t => t.Tessera == tessera && !t.Riuscito && t.Momento > da, ct);
        if (perTessera >= o.TentativiPerTessera) return true;

        var perOrigine = await db.TentativiAccesso
            .CountAsync(t => t.Origine == origine && !t.Riuscito && t.Momento > da, ct);
        return perOrigine >= o.TentativiPerOrigine;
    }

    public async Task RegistraTentativoAsync(string tessera, string origine, bool riuscito, CancellationToken ct)
    {
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        db.TentativiAccesso.Add(new TentativoAccesso
        {
            Tessera = tessera.Length > 20 ? tessera[..20] : tessera,
            Origine = origine, Momento = tempo.GetUtcNow(), Riuscito = riuscito
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Verifica tessera e codice fiscale presso FITAB.</summary>
    public async Task<Tesserato?> VerificaPressoFitabAsync(string tessera, string cf, CancellationToken ct)
    {
        var esito = await fonte.ChiamaAsync(Corsia.Veloce, (a, c) => a.LoginAsync(tessera, cf, c), ct);
        return esito.Riuscito ? esito.Tesserato : null;
    }

    public async Task<RisultatoAccesso> AccediAsync(RichiestaAccesso richiesta, string? ip, CancellationToken ct)
    {
        var tessera = Normalizza(richiesta.Tessera);
        var cf = Normalizza(richiesta.CodiceFiscale);
        var origine = HashOrigine(ip);

        if (tessera.Length is 0 or > 20 || cf.Length != 16 || !cf.All(char.IsAsciiLetterOrDigit))
            return new(EsitoAccesso.CredenzialiNonValide);

        if (await BloccatoAsync(tessera, origine, ct))
            return new(EsitoAccesso.TroppiTentativi);

        var tesserato = await VerificaPressoFitabAsync(tessera, cf, ct);
        await RegistraTentativoAsync(tessera, origine, tesserato is not null, ct);

        if (tesserato is null) return new(EsitoAccesso.CredenzialiNonValide);

        var ora = tempo.GetUtcNow();
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var utente = await db.Utenti.FirstOrDefaultAsync(u => u.Tessera == tessera, ct);
        if (utente is null)
        {
            utente = new Utente { Tessera = tessera, CreatoIl = ora };
            db.Utenti.Add(utente);
        }

        utente.Nominativo = tesserato.Nominativo;
        utente.Tipo = tesserato.Tipo;
        utente.IdCircolo = tesserato.IdCircolo;
        utente.Associazione = tesserato.Associazione;
        utente.DataValidita = tesserato.DataValidita;
        utente.UltimoAccesso = ora;

        if (richiesta.Consenso)
        {
            utente.CodiceFiscaleCifrato = cifratura.CifraCodiceFiscale(cf);
            utente.ConsensoVersione = Consenso.VersioneCorrente;
            utente.ConsensoIl = ora;
        }
        else
        {
            // Accesso senza consenso: se c'era un consenso precedente, decade.
            RevocaConsenso(db, utente);
        }

        await db.SaveChangesAsync(ct);

        var dispositivo = richiesta.Dispositivo == TipoDispositivo.Web ? TipoDispositivo.Web : TipoDispositivo.App;
        var (rinnovo, _) = NuovaSessione(db, utente.Id, Guid.NewGuid(), dispositivo, ora);
        await db.SaveChangesAsync(ct);

        return Risultato(utente, rinnovo, dispositivo);
    }

    public async Task<RisultatoAccesso?> RinnovaAsync(string? tokenRinnovo, string dispositivo, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tokenRinnovo) || tokenRinnovo.Length > 100) return null;

        var hash = ServizioToken.Hash(tokenRinnovo);
        var ora = tempo.GetUtcNow();

        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var sessione = await db.Sessioni.Include(s => s.Utente)
            .FirstOrDefaultAsync(s => s.HashToken == hash, ct);

        if (sessione?.Utente is null || sessione.RevocataIl is not null || sessione.ScadeIl <= ora)
            return null;

        if (sessione.UsataIl is { } usata && ora - usata > TolleranzaRinnovo)
        {
            // Un token gia' ruotato che ricompare: qualcuno lo ha copiato.
            // Si chiude l'intera famiglia, utente legittimo compreso.
            log.LogWarning("Riuso di un token di rinnovo: revocata la famiglia della sessione {Sessione}", sessione.Id);
            await RevocaFamigliaAsync(db, sessione.Famiglia, ora, ct);
            return null;
        }

        sessione.UsataIl ??= ora;
        sessione.Utente.UltimoAccesso = ora;

        var (rinnovo, _) = NuovaSessione(db, sessione.UtenteId, sessione.Famiglia, sessione.Dispositivo, ora);
        await db.SaveChangesAsync(ct);

        return Risultato(sessione.Utente, rinnovo, sessione.Dispositivo);
    }

    public async Task EsciAsync(string? tokenRinnovo, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tokenRinnovo) || tokenRinnovo.Length > 100) return;

        var hash = ServizioToken.Hash(tokenRinnovo);
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var famiglia = await db.Sessioni.Where(s => s.HashToken == hash)
            .Select(s => (Guid?)s.Famiglia).FirstOrDefaultAsync(ct);
        if (famiglia is not null)
            await RevocaFamigliaAsync(db, famiglia.Value, tempo.GetUtcNow(), ct);
    }

    public static void RevocaConsenso(FitabDb db, Utente utente)
    {
        utente.CodiceFiscaleCifrato = null;
        utente.ConsensoVersione = null;
        utente.ConsensoIl = null;

        if (utente.Id != 0)
            db.DatiPersonali.RemoveRange(db.DatiPersonali.Where(d => d.UtenteId == utente.Id));
    }

    public static ProfiloUtente Profilo(Utente u) => new()
    {
        Tessera = u.Tessera,
        Nominativo = u.Nominativo,
        Tipo = u.Tipo,
        IdCircolo = u.IdCircolo,
        Associazione = u.Associazione,
        DataValidita = u.DataValidita,
        Consenso = u.CodiceFiscaleCifrato is not null && u.ConsensoVersione == Consenso.VersioneCorrente
    };

    private (string Token, Sessione Sessione) NuovaSessione(
        FitabDb db, int utenteId, Guid famiglia, string dispositivo, DateTimeOffset ora)
    {
        var valore = ServizioToken.NuovoTokenRinnovo();
        var sessione = new Sessione
        {
            Id = Guid.NewGuid(),
            UtenteId = utenteId,
            Famiglia = famiglia,
            HashToken = ServizioToken.Hash(valore),
            Dispositivo = dispositivo,
            CreataIl = ora,
            ScadeIl = ora + opzioniToken.Value.DurataRinnovo
        };
        db.Sessioni.Add(sessione);
        return (valore, sessione);
    }

    private RisultatoAccesso Risultato(Utente utente, string rinnovo, string dispositivo)
    {
        var (accesso, scade) = token.CreaAccesso(utente.Id, utente.Tessera);
        return new RisultatoAccesso(EsitoAccesso.Riuscito, new RispostaSessione
        {
            TokenAccesso = accesso,
            ScadeIl = scade,
            // Sul web il token di rinnovo va solo nel cookie HttpOnly.
            TokenRinnovo = dispositivo == TipoDispositivo.Web ? null : rinnovo,
            Profilo = Profilo(utente)
        }, rinnovo);
    }

    private static Task RevocaFamigliaAsync(FitabDb db, Guid famiglia, DateTimeOffset ora, CancellationToken ct) =>
        db.Sessioni.Where(s => s.Famiglia == famiglia && s.RevocataIl == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevocataIl, ora), ct);
}
