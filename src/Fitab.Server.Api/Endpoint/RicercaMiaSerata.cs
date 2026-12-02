using System.Text.Json;
using Fitab.Contracts;
using Fitab.Core.Models;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Fitab.Server.Api.Endpoint;

/// <summary>
/// Trova il torneo live di oggi in cui gioca il tesserato.
/// <para>
/// FITAB non ha una chiamata "dove gioco stasera": marca la coppia del tesserato
/// solo se gli si chiede un torneo alla volta con la sua tessera, e nel live i
/// giocatori hanno un id interno diverso dalla tessera. Chiedere tutti i tornei
/// della serata, utente per utente, vorrebbe dire decine di chiamate a FITAB.
/// </para>
/// <para>
/// Quindi due passi: prima si cerca il nome nelle classifiche live di oggi che il
/// worker tiene gia' in archivio (abbinamenti ai tavoli compresi), poi si chiede
/// conferma a FITAB con la tessera solo per quei pochi tornei. Un omonimo viene
/// scartato dalla conferma.
/// </para>
/// </summary>
public sealed class RicercaMiaSerata(
    IDbContextFactory<FitabDb> fabbrica, Archivio archivio, FonteFitab fonte,
    IMemoryCache cache, TimeProvider tempo)
{
    private const int CandidatiMassimi = 3;
    private static readonly TimeSpan Validita = TimeSpan.FromSeconds(60);

    public async Task<MiaSerata?> CercaAsync(Utente utente, CancellationToken ct)
    {
        var chiaveCache = $"mia-serata:{utente.Tessera}";
        if (cache.TryGetValue(chiaveCache, out MiaSerata? copia)) return copia;

        var trovata = await CalcolaAsync(utente, ct);
        cache.Set(chiaveCache, trovata, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = Validita,
            Size = 1
        });
        return trovata;
    }

    private async Task<MiaSerata?> CalcolaAsync(Utente utente, CancellationToken ct)
    {
        var tornei = await archivio.LeggiAsync<List<LiveTorneo>>(Chiavi.LiveTornei, ct);
        if (tornei is null) return null;

        var oggi = Politiche.OggiItalia(tempo);
        var diOggi = tornei.Valore.Where(t => t.Data == oggi).ToDictionary(t => t.Codice);
        if (diOggi.Count == 0) return null;

        var nomi = await NomiAsync(utente, ct);
        if (nomi.Count == 0) return null;

        var candidati = await CandidatiAsync(nomi, diOggi.Keys, ct);

        foreach (var id in candidati.Take(CandidatiMassimi))
        {
            var serata = await ConfermaAsync(diOggi[id], utente.Tessera, ct);
            if (serata is not null) return serata;
        }

        return null;
    }

    /// <summary>
    /// Come il tesserato compare nelle classifiche live. Il nome della classifica
    /// nazionale ha lo stesso formato del live ("COGNOME NOME"); quello del profilo
    /// fa da riserva.
    /// </summary>
    private async Task<List<string>> NomiAsync(Utente utente, CancellationToken ct)
    {
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var daClassifica = await db.VociClassifica.AsNoTracking()
            .Where(v => v.Tessera == utente.Tessera)
            .Select(v => v.CognomeNome)
            .Distinct()
            .ToListAsync(ct);

        return daClassifica.Append(utente.Nominativo)
            .Select(n => n.Trim().ToUpperInvariant())
            .Where(n => n.Length >= 5)
            .Distinct()
            .ToList();
    }

    /// <summary>Tornei di oggi le cui classifiche archiviate contengono uno dei nomi.</summary>
    private async Task<List<string>> CandidatiAsync(
        IReadOnlyList<string> nomi, IEnumerable<string> idDiOggi, CancellationToken ct)
    {
        var inizio = new DateTimeOffset(DateTime.SpecifyKind(Politiche.OraItalia(tempo).Date, DateTimeKind.Unspecified),
            Politiche.FusoItalia.GetUtcOffset(tempo.GetUtcNow()));

        var prefissi = idDiOggi.Select(id => $"live:classifica:{id}:").ToHashSet();

        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var trovati = new List<string>();

        foreach (var nome in nomi)
        {
            // Il JSON e' scritto con lo stesso serializzatore: cosi' apostrofi e
            // accenti hanno lo stesso escape, e le virgolette impongono il campo intero.
            var modello = "%" + EscapeLike(JsonSerializer.Serialize(nome, Archivio.Json)) + "%";

            var chiavi = await db.Documenti.AsNoTracking()
                .Where(d => d.Chiave.StartsWith("live:classifica:")
                            && d.VerificatoIl >= inizio
                            && EF.Functions.Like(d.Json, modello, "\\"))
                .Select(d => d.Chiave)
                .ToListAsync(ct);

            trovati.AddRange(chiavi
                .Where(k => prefissi.Any(k.StartsWith))
                .Select(k => k.Split(':')[2]));
        }

        // Prima il torneo in cui il nome compare piu' volte (piu' turni giocati).
        return trovati.GroupBy(id => id).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
    }

    private async Task<MiaSerata?> ConfermaAsync(LiveTorneo torneo, string tessera, CancellationToken ct)
    {
        IReadOnlyList<LiveTurno> turni;
        try
        {
            turni = await fonte.ChiamaAsync(Corsia.Veloce, (a, c) => a.GetLiveTurniAsync(torneo.Codice, tessera, c), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        var miei = turni.Where(t => t.SonoQui).ToList();
        if (miei.Count == 0) return null;

        // L'ultimo turno giocato in cui compare; se non ce ne sono, l'abbinamento ai tavoli.
        var turno = miei.InOrdineDiGioco().LastOrDefault()
                    ?? miei.FirstOrDefault(t => t.Tipo == TipoTurno.Abbinamenti)
                    ?? miei[0];

        LiveRiga? riga = null;
        try
        {
            var righe = await fonte.ChiamaAsync(Corsia.Veloce,
                (a, c) => a.GetLiveClassificaAsync(torneo.Codice, turno.Codice, turno.Girone, tessera, c), ct);
            riga = righe.FirstOrDefault(r => r.SonoIo);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Il tavolo e' un di piu': senza, la scheda in home resta valida.
        }

        var posizione = turno.Giocato && turno.Posizione is { Length: > 0 } p && p != "0°" ? p : "";

        return new MiaSerata
        {
            Torneo = torneo,
            // Il girone si mostra solo se il torneo si divide: altrimenti e' sempre "A".
            Girone = turni.Select(t => t.Girone).Distinct().Count() > 1 ? turno.Girone : "",
            Turno = turno.Codice,
            // "07° Danese - girone C" -> "07° Danese": il girone la home lo mostra a parte.
            DescrizioneTurno = turno.Tipo == TipoTurno.Abbinamenti ? "" : turno.Descrizione.Split(" - ")[0].Trim(),
            Posizione = posizione,
            Tavolo = riga?.NumTavolo is > 0 ? riga.NumTavolo : null,
            Coppia = riga?.DescrizioneCoppia ?? "",
            VP = turno.Giocato ? riga?.VP ?? 0 : 0
        };
    }

    private static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
}
