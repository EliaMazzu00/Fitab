using Fitab.Core.Models;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Sync.Lavori;

/// <summary>
/// Elenco dei tornei live, ogni due minuti. Ogni torneo visto finisce anche in
/// <c>fitab.LiveArchivio</c>, dove resta dopo che FITAB lo ha tolto (una settimana).
/// </summary>
public sealed class LavoroLiveElenco(
    FonteFitab fonte, Archivio archivio, IDbContextFactory<FitabDb> fabbrica, TimeProvider tempo) : Lavoro
{
    public override string Nome => "live-elenco";
    public override TimeSpan Intervallo => TimeSpan.FromMinutes(2);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        await fonte.AggiornaAsync(Chiavi.LiveTornei, (a, c) => a.GetLiveTorneiAsync(null, c), Corsia.Veloce, ct);

        var tornei = await archivio.LeggiAsync<List<LiveTorneo>>(Chiavi.LiveTornei, ct);
        if (tornei is null || tornei.Valore.Count == 0) return;

        var ora = tempo.GetUtcNow();
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var codici = tornei.Valore.Select(t => t.Codice).ToList();
        var esistenti = await db.LiveArchivio.Where(l => codici.Contains(l.Codice))
            .ToDictionaryAsync(l => l.Codice, ct);

        foreach (var t in tornei.Valore)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(t, Archivio.Json);
            if (esistenti.TryGetValue(t.Codice, out var riga))
            {
                riga.Json = json;
                riga.Data = t.Data;
                riga.IdCircolo = t.IdCircolo;
                riga.UltimaVista = ora;
            }
            else
            {
                db.LiveArchivio.Add(new LiveArchivio
                {
                    Codice = t.Codice, Data = t.Data, IdCircolo = t.IdCircolo, Json = json,
                    PrimaVista = ora, UltimaVista = ora
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Logica comune: aggiorna turni e classifiche di un torneo live.</summary>
public sealed class AggiornatoreLive(FonteFitab fonte, Archivio archivio, TimeProvider tempo)
{
    /// <summary>
    /// Scarica i turni del torneo e le classifiche dei turni giocati. L'ultimo turno di
    /// ogni girone si aggiorna sempre; gli altri solo se la copia ha piu' di
    /// <paramref name="validitaTurniChiusi"/>, perche' di norma non cambiano piu'.
    /// </summary>
    public async Task AggiornaTorneoAsync(string id, TimeSpan validitaTurniChiusi, CancellationToken ct)
    {
        await fonte.AggiornaAsync(Chiavi.LiveTurni(id), (a, c) => a.GetLiveTurniAsync(id, null, c), Corsia.Veloce, ct);

        var turni = await archivio.LeggiAsync<List<LiveTurno>>(Chiavi.LiveTurni(id), ct);
        if (turni is null) return;

        var ora = tempo.GetUtcNow();

        foreach (var girone in turni.Valore.GroupBy(t => t.Girone))
        {
            // Abbinamenti ai tavoli ("0-P"): nessun punteggio, ma dicono chi gioca
            // e dove gia' prima del primo risultato. Servono alla home per
            // riconoscere "il mio torneo di stasera".
            if (girone.FirstOrDefault(t => t.Tipo == TipoTurno.Abbinamenti) is { } abbinamenti)
            {
                var chiaveAbb = Chiavi.LiveClassifica(id, abbinamenti.Codice, abbinamenti.Girone);
                var docAbb = await archivio.LeggiGrezzoAsync(chiaveAbb, ct);
                if (docAbb is null || ora - docAbb.VerificatoIl >= validitaTurniChiusi)
                {
                    await fonte.AggiornaAsync(chiaveAbb,
                        (a, c) => a.GetLiveClassificaAsync(id, abbinamenti.Codice, abbinamenti.Girone, null, c),
                        Corsia.Veloce, ct);
                }
            }

            var giocati = girone.InOrdineDiGioco().ToList();
            for (var i = 0; i < giocati.Count; i++)
            {
                var turno = giocati[i];
                var chiave = Chiavi.LiveClassifica(id, turno.Codice, turno.Girone);
                var ultimo = i == giocati.Count - 1;

                if (!ultimo)
                {
                    var doc = await archivio.LeggiGrezzoAsync(chiave, ct);
                    if (doc is not null && ora - doc.VerificatoIl < validitaTurniChiusi) continue;
                }

                await fonte.AggiornaAsync(chiave,
                    (a, c) => a.GetLiveClassificaAsync(id, turno.Codice, turno.Girone, null, c),
                    Corsia.Veloce, ct);
            }
        }
    }
}

/// <summary>
/// Tornei live di oggi, ogni 20 secondi: e' la serata in corso. Gli abbinamenti
/// arrivano a turno appena chiuso e l'app deve vederli subito.
/// </summary>
public sealed class LavoroLiveInCorso(
    AggiornatoreLive aggiornatore, Archivio archivio, TimeProvider tempo, ILogger<LavoroLiveInCorso> log) : Lavoro
{
    public override string Nome => "live-in-corso";
    public override TimeSpan Intervallo => TimeSpan.FromSeconds(20);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var tornei = await archivio.LeggiAsync<List<LiveTorneo>>(Chiavi.LiveTornei, ct);
        if (tornei is null) return;

        var oggi = Politiche.OggiItalia(tempo);
        foreach (var t in tornei.Valore.Where(t => t.Data == oggi))
        {
            try
            {
                await aggiornatore.AggiornaTorneoAsync(t.Codice, TimeSpan.FromMinutes(2), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogInformation(ex, "Torneo live {Torneo} non aggiornato", t.Codice);
            }
        }
    }
}

/// <summary>
/// Tornei live dei giorni scorsi ancora nell'elenco FITAB: di rado, perche' a volte
/// un arbitro spedisce in ritardo un turno rimasto indietro.
/// </summary>
public sealed class LavoroLiveRecenti(
    AggiornatoreLive aggiornatore, Archivio archivio, TimeProvider tempo, ILogger<LavoroLiveRecenti> log) : Lavoro
{
    public override string Nome => "live-recenti";
    public override TimeSpan Intervallo => TimeSpan.FromMinutes(15);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var tornei = await archivio.LeggiAsync<List<LiveTorneo>>(Chiavi.LiveTornei, ct);
        if (tornei is null) return;

        var oggi = Politiche.OggiItalia(tempo);
        foreach (var t in tornei.Valore.Where(t => t.Data != oggi))
        {
            try
            {
                await aggiornatore.AggiornaTorneoAsync(t.Codice, TimeSpan.FromHours(6), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogInformation(ex, "Torneo live {Torneo} non aggiornato", t.Codice);
            }
        }
    }
}
