using System.Text.RegularExpressions;
using Fitab.Contracts;
using Fitab.Core.Models;
using Fitab.Server.Api.Sicurezza;
using Fitab.Server.Dati;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Fitab.Server.Api.Endpoint;

/// <summary>
/// Endpoint pubblici. Rispecchiano uno a uno i metodi di <c>IFitabApi</c>, cosi' il
/// client puo' implementare la stessa interfaccia sopra la nostra API e le pagine
/// dell'app non cambiano.
/// <para>
/// Quasi tutto e' una lettura di un documento gia' pronto. Se il documento manca (es.
/// la classifica di un anno passato) lo si scarica da FITAB al volo e resta salvato.
/// </para>
/// </summary>
public static partial class EndpointDati
{
    [GeneratedRegex(@"^[A-Za-z0-9\-]{1,64}$")]
    private static partial Regex SchemaId();

    [GeneratedRegex(@"^[A-Za-z0-9\-]{1,16}$")]
    private static partial Regex SchemaTurno();

    [GeneratedRegex(@"^[A-Za-z0-9]{0,8}$")]
    private static partial Regex SchemaGirone();

    public static RouteGroupBuilder MapEndpointDati(this RouteGroupBuilder api)
    {
        // --- News -------------------------------------------------------------

        api.MapGet("/news", async (HttpContext ctx, FonteFitab fonte, CancellationToken ct) =>
            Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.News, TimeSpan.FromMinutes(30),
                (a, c) => a.GetNewsAsync(0, c), Corsia.Veloce, ct)));

        api.MapGet("/news/{anno:int}/{progressivo:int}", async (
            int anno, int progressivo, HttpContext ctx, FonteFitab fonte, Archivio archivio, CancellationToken ct) =>
        {
            var id = new ContenutoId(anno, progressivo);

            // L'elenco contiene gia' il testo completo: di solito basta quello.
            var elenco = await archivio.LeggiAsync<List<News>>(Chiavi.News, ct);
            var trovata = elenco?.Valore.FirstOrDefault(n => n.Id == id);
            if (trovata is not null) return Risposte.Oggetto(ctx, trovata, elenco!.VerificatoIl);

            var doc = await fonte.OttieniAsync(Chiavi.NewsDettaglio(id), TimeSpan.FromHours(6),
                (a, c) => a.GetNewsAsync(id, c), Corsia.Veloce, ct);
            return Risposte.Documento(ctx, doc);
        });

        // --- Tornei -----------------------------------------------------------

        api.MapGet("/calendario", async (
            DateOnly? da, string? rilevanza, HttpContext ctx,
            FonteFitab fonte, TimeProvider tempo, CancellationToken ct) =>
        {
            var oggi = Politiche.OggiItalia(tempo);
            var (tornei, verificato) = await CalendarioAsync(da, oggi, fonte, ct);

            if (!string.IsNullOrEmpty(rilevanza))
            {
                if (!Enum.TryParse<Rilevanza>(rilevanza, true, out var r)) return Results.BadRequest();
                tornei = tornei.Where(t => t.Rilevanza == r).ToList();
            }

            return Risposte.Oggetto(ctx, tornei, verificato);
        });

        api.MapGet("/tornei/{anno:int}/{progressivo:int}", async (
            int anno, int progressivo, HttpContext ctx, FonteFitab fonte, CancellationToken ct) =>
        {
            var id = new ContenutoId(anno, progressivo);
            return Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.Torneo(id), TimeSpan.FromHours(6),
                (a, c) => a.GetTorneoAsync(id, c), Corsia.Veloce, ct));
        });

        // --- Circoli e arbitri ------------------------------------------------

        api.MapGet("/circoli", async (HttpContext ctx, FonteFitab fonte, CancellationToken ct) =>
            Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.Circoli, TimeSpan.FromHours(48),
                (a, c) => a.GetCircoliAsync(c), Corsia.Veloce, ct)));

        api.MapGet("/circoli/{codice:int}", async (
            int codice, HttpContext ctx, FonteFitab fonte, Archivio archivio, CancellationToken ct) =>
        {
            var elenco = await archivio.LeggiAsync<List<Circolo>>(Chiavi.Circoli, ct);
            var trovato = elenco?.Valore.FirstOrDefault(c => c.Codice == codice);
            if (trovato is not null) return Risposte.Oggetto(ctx, trovato, elenco!.VerificatoIl);

            return Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.Circolo(codice), TimeSpan.FromHours(24),
                (a, c) => a.GetCircoloAsync(codice, c), Corsia.Veloce, ct));
        });

        api.MapGet("/arbitri", async (int? anno, HttpContext ctx, FonteFitab fonte, CancellationToken ct) =>
        {
            var a_ = anno ?? 0;
            if (a_ != 0 && a_ is < 2000 or > 2100) return Results.BadRequest();
            return Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.Arbitri(a_), TimeSpan.FromHours(48),
                (a, c) => a.GetArbitriAsync(a_, c), Corsia.Veloce, ct));
        });

        // --- Classifiche ------------------------------------------------------

        api.MapGet("/classifiche/{tipo:int}", async (
            int tipo, int? da, int? circolo, HttpContext ctx,
            FonteFitab fonte, TimeProvider tempo, CancellationToken ct) =>
        {
            var daPosizione = da ?? 1;
            if (tipo is not (1 or >= 2000 and <= 2100) || daPosizione is < 1 or > 100_000 || circolo is < 0)
                return Results.BadRequest();

            var attivi = Politiche.TipiClassificaAttivi(Politiche.OggiItalia(tempo));

            // Le classifiche tenute aggiornate dal worker si fidano della copia a lungo;
            // quelle degli anni passati non cambiano piu'.
            var validita = !attivi.Contains(tipo) ? TimeSpan.FromDays(7)
                : circolo is null ? TimeSpan.FromHours(30)
                : TimeSpan.FromHours(2);

            var corsia = circolo is null ? Corsia.Lenta : Corsia.Veloce;

            return Risposte.Documento(ctx, await fonte.OttieniAsync(
                Chiavi.Classifica(tipo, circolo, daPosizione), validita,
                (a, c) => a.GetClassificaAsync(tipo, daPosizione, circolo, false, c), corsia, ct));
        });

        api.MapGet("/classifiche/{tipo:int}/cerca", async (
            int tipo, string? q, HttpContext ctx, IDbContextFactory<FitabDb> fabbrica, CancellationToken ct) =>
        {
            var testo = (q ?? "").Trim();
            if (testo.Length is < 2 or > 60) return Results.BadRequest();

            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var voci = await db.VociClassifica.AsNoTracking()
                .Where(v => v.Tipo == tipo && (v.CognomeNome.Contains(testo) || v.Tessera == testo))
                .OrderBy(v => v.Posizione).Take(50)
                .Select(v => new VoceClassifica
                {
                    Posizione = v.Posizione, CognomeNome = v.CognomeNome, Tessera = v.Tessera,
                    Punti = v.Punti, IdCircolo = v.IdCircolo, Circolo = v.Circolo,
                    Regione = v.Regione, Provincia = v.Provincia, Categoria = (Categoria)v.Categoria
                })
                .ToListAsync(ct);

            return Risposte.Oggetto(ctx, voci);
        });

        // --- Live -------------------------------------------------------------

        api.MapGet("/live/tornei", async (HttpContext ctx, FonteFitab fonte, CancellationToken ct) =>
            Risposte.Documento(ctx, await fonte.OttieniAsync(Chiavi.LiveTornei, TimeSpan.FromMinutes(5),
                (a, c) => a.GetLiveTorneiAsync(null, c), Corsia.Veloce, ct)));

        api.MapGet("/live/tornei/{id}/turni", async (
            string id, HttpContext ctx, FonteFitab fonte, Archivio archivio, IMemoryCache cache, CancellationToken ct) =>
        {
            if (!SchemaId().IsMatch(id)) return Results.BadRequest();

            var personale = await PersonaleAsync(ctx, cache, $"turni:{id}", fonte,
                (a, tessera, c) => a.GetLiveTurniAsync(id, tessera, c), ct);
            if (personale is not null) return Risposte.Oggetto(ctx, personale);

            var chiave = Chiavi.LiveTurni(id);
            return Risposte.Documento(ctx, await fonte.OttieniAsync(chiave, await ValiditaLiveAsync(archivio, chiave, ct),
                (a, c) => a.GetLiveTurniAsync(id, null, c), Corsia.Veloce, ct));
        });

        api.MapGet("/live/tornei/{id}/turni/{turno}/classifica", async (
            string id, string turno, string? girone, HttpContext ctx,
            FonteFitab fonte, Archivio archivio, IMemoryCache cache, CancellationToken ct) =>
        {
            var g = girone ?? "";
            if (!SchemaId().IsMatch(id) || !SchemaTurno().IsMatch(turno) || !SchemaGirone().IsMatch(g))
                return Results.BadRequest();

            var personale = await PersonaleAsync(ctx, cache, $"classifica:{id}:{turno}:{g}", fonte,
                (a, tessera, c) => a.GetLiveClassificaAsync(id, turno, g, tessera, c), ct);
            if (personale is not null) return Risposte.Oggetto(ctx, personale);

            var chiave = Chiavi.LiveClassifica(id, turno, g);
            return Risposte.Documento(ctx, await fonte.OttieniAsync(chiave, await ValiditaLiveAsync(archivio, chiave, ct),
                (a, c) => a.GetLiveClassificaAsync(id, turno, g, null, c), Corsia.Veloce, ct));
        });

        // --- Allegati ---------------------------------------------------------

        api.MapGet("/allegati/{tipo}/{nome}", async (
            string tipo, string nome, HttpContext ctx, ArchivioAllegati allegati, CancellationToken ct) =>
        {
            if (!ArchivioAllegati.TipoValido(tipo) || !ArchivioAllegati.NomeValido(nome))
                return Results.NotFound();

            var percorso = await allegati.OttieniAsync(tipo, nome, ct);
            if (percorso is null) return Results.NotFound();

            ctx.Response.Headers.CacheControl = "public, max-age=86400";
            ctx.Response.Headers.ContentDisposition = $"inline; filename=\"{nome}\"";
            return Results.File(percorso, "application/pdf", enableRangeProcessing: true);
        });

        // --- Stato ------------------------------------------------------------

        api.MapGet("/stato", async (IDbContextFactory<FitabDb> fabbrica, TimeProvider tempo, CancellationToken ct) =>
        {
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var lavori = await db.StatoLavori.AsNoTracking().OrderBy(s => s.Nome).ToListAsync(ct);
            return Results.Ok(new StatoServer
            {
                Ora = tempo.GetUtcNow(),
                Lavori = lavori.Select(l => new StatoLavoro
                {
                    Nome = l.Nome,
                    UltimoSuccesso = l.UltimoSuccesso,
                    InErrore = l.ErroreIl is not null && (l.UltimoSuccesso is null || l.ErroreIl > l.UltimoSuccesso)
                }).ToList()
            });
        });

        return api;
    }

    /// <summary>
    /// Calendario da una data. Da oggi in poi basta il documento corrente; dall'inizio
    /// dello storico si unisce lo storico (passato) al corrente (futuro, piu' fresco);
    /// prima ancora si chiede a FITAB.
    /// </summary>
    private static async Task<(List<Torneo>, DateTimeOffset)> CalendarioAsync(
        DateOnly? da, DateOnly oggi, FonteFitab fonte, CancellationToken ct)
    {
        var corrente = Archivio.Deserializza<List<Torneo>>(await fonte.OttieniAsync(
            Chiavi.Calendario, TimeSpan.FromMinutes(30), (a, c) => a.GetCalendarioAsync(null, null, c), Corsia.Veloce, ct));

        if (da is null || da >= oggi)
            return (Filtra(corrente.Valore, da), corrente.VerificatoIl);

        var inizio = Politiche.InizioStorico(oggi);
        if (da >= inizio)
        {
            var storico = Archivio.Deserializza<List<Torneo>>(await fonte.OttieniAsync(
                Chiavi.CalendarioStorico, TimeSpan.FromHours(13),
                (a, c) => a.GetCalendarioAsync(inizio, null, c), Corsia.Veloce, ct));

            var futuri = corrente.Valore.Select(t => t.Id).ToHashSet();
            var unione = storico.Valore.Where(t => !futuri.Contains(t.Id)).Concat(corrente.Valore);
            return (Filtra(unione, da), storico.VerificatoIl);
        }

        var vecchio = Archivio.Deserializza<List<Torneo>>(await fonte.OttieniAsync(
            Chiavi.CalendarioDa(da.Value), TimeSpan.FromHours(24),
            (a, c) => a.GetCalendarioAsync(da, null, c), Corsia.Veloce, ct));
        return (vecchio.Valore, vecchio.VerificatoIl);
    }

    private static List<Torneo> Filtra(IEnumerable<Torneo> tornei, DateOnly? da) =>
        da is null
            ? tornei.ToList()
            : tornei.Where(t => (t.AData ?? t.DaData) is null || (t.AData ?? t.DaData) >= da).ToList();

    /// <summary>
    /// Un torneo che cambia (serata in corso) si rilegge spesso; uno fermo da ore no,
    /// altrimenti ogni richiesta su un torneo vecchio tornerebbe a interrogare FITAB.
    /// </summary>
    private static async Task<TimeSpan> ValiditaLiveAsync(Archivio archivio, string chiave, CancellationToken ct)
    {
        var doc = await archivio.LeggiGrezzoAsync(chiave, ct);
        return doc is not null && DateTimeOffset.UtcNow - doc.AggiornatoIl > TimeSpan.FromHours(6)
            ? TimeSpan.FromHours(6)
            : TimeSpan.FromSeconds(60);
    }

    /// <summary>
    /// Per un utente autenticato, il live va chiesto a FITAB con la sua tessera: solo
    /// cosi' FITAB marca la sua coppia (nel live i giocatori hanno un id interno diverso
    /// dalla tessera, quindi il server non puo' calcolarlo da se'). Copia di 20 secondi
    /// per utente; se FITAB non risponde si ripiega sui dati condivisi.
    /// </summary>
    private static async Task<T?> PersonaleAsync<T>(
        HttpContext ctx, IMemoryCache cache, string chiave, FonteFitab fonte,
        Func<Core.Abstractions.IFitabApi, string, CancellationToken, Task<T>> scarica,
        CancellationToken ct) where T : class
    {
        var tessera = ctx.User.FindFirst(Rivendicazioni.Tessera)?.Value;
        if (string.IsNullOrEmpty(tessera)) return null;

        var chiaveCache = $"personale:{tessera}:{chiave}";
        if (cache.TryGetValue(chiaveCache, out T? copia)) return copia;

        try
        {
            var valore = await fonte.ChiamaAsync(Corsia.Veloce, (a, c) => scarica(a, tessera, c), ct);
            cache.Set(chiaveCache, valore, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(20),
                Size = 1
            });
            return valore;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
