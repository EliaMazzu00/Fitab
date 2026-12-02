using Fitab.Core.Models;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Sync.Lavori;

/// <summary>
/// Classifica nazionale completa, ogni notte.
/// <para>
/// E' la ragione per cui esiste il server: ogni pagina costa ~24 secondi a FITAB e
/// i tesserati sono oltre 6.000, cioe' ~120 pagine per tipo. Sul telefono era
/// impensabile; qui gira di notte sulla corsia lenta, senza disturbare il live.
/// </para>
/// <para>
/// Le pagine diventano documenti (le stesse che chiede l'app) e le righe finiscono
/// anche in <c>fitab.ClassificaVoce</c>, sostituite in blocco solo a download
/// completo: una classifica a meta' non sostituisce mai quella intera di ieri.
/// Ogni giorno si salva anche la fotografia in <c>fitab.ClassificaStorico</c>.
/// </para>
/// </summary>
public sealed class LavoroClassificaNazionale(
    FonteFitab fonte,
    IDbContextFactory<FitabDb> fabbrica,
    TimeProvider tempo,
    IConfiguration config,
    ILogger<LavoroClassificaNazionale> log) : Lavoro
{
    /// <summary>Tetto di sicurezza: oltre, qualcosa non va nella paginazione.</summary>
    private const int PagineMassime = 400;

    public override string Nome => "classifica-nazionale";
    public override TimeSpan Intervallo => TimeSpan.FromHours(24);

    private int OraAvvio => config.GetValue("Sync:OraClassificaNazionale", 2);

    /// <summary>Ogni notte all'ora configurata; subito, se l'ultima e' di oltre un giorno fa.</summary>
    public override DateTimeOffset ProssimoAvvio(DateTimeOffset? ultimoSuccesso, DateTimeOffset ora)
    {
        if (ultimoSuccesso is null || ora - ultimoSuccesso.Value > TimeSpan.FromHours(30)) return ora;

        var locale = TimeZoneInfo.ConvertTime(ora, Politiche.FusoItalia);
        var turno = new DateTimeOffset(locale.Date.AddHours(OraAvvio), locale.Offset);

        // Turno di oggi gia' fatto: domani. Turno di oggi saltato (servizio fermo):
        // e' nel passato, quindi parte subito.
        return turno <= ultimoSuccesso.Value ? turno.AddDays(1) : turno;
    }

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var oggi = Politiche.OggiItalia(tempo);
        foreach (var tipo in Politiche.TipiClassificaAttivi(oggi))
            await ScaricaTipoAsync(tipo, oggi, ct);
    }

    private async Task ScaricaTipoAsync(int tipo, DateOnly oggi, CancellationToken ct)
    {
        var tutte = new List<VoceClassifica>();

        for (var pagina = 0; pagina < PagineMassime; pagina++)
        {
            var da = pagina * Politiche.VociPerPagina + 1;
            List<VoceClassifica> voci = [];

            await fonte.AggiornaAsync(Chiavi.Classifica(tipo, null, da), async (a, c) =>
            {
                voci = [.. await a.GetClassificaAsync(tipo, da, null, false, c)];
                return voci;
            }, Corsia.Lenta, ct);

            tutte.AddRange(voci);
            if (voci.Count < Politiche.VociPerPagina) break;
        }

        if (tutte.Count == 0)
        {
            log.LogWarning("Classifica {Tipo} vuota: non sostituisco quella esistente", tipo);
            return;
        }

        await SostituisciAsync(tipo, oggi, tutte, ct);
        log.LogInformation("Classifica {Tipo}: {Voci} voci", tipo, tutte.Count);
    }

    private async Task SostituisciAsync(int tipo, DateOnly oggi, List<VoceClassifica> voci, CancellationToken ct)
    {
        var ora = tempo.GetUtcNow();
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        await using var transazione = await db.Database.BeginTransactionAsync(ct);

        await db.VociClassifica.Where(v => v.Tipo == tipo).ExecuteDeleteAsync(ct);
        db.VociClassifica.AddRange(voci.Select(v => new VoceClassificaDb
        {
            Tipo = tipo,
            Posizione = v.Posizione,
            Tessera = Tronca(v.Tessera, 20),
            CognomeNome = Tronca(v.CognomeNome, 120),
            Punti = v.Punti,
            IdCircolo = v.IdCircolo,
            Circolo = Tronca(v.Circolo, 200),
            Regione = Tronca(v.Regione, 60),
            Provincia = Tronca(v.Provincia, 60),
            Categoria = (int)v.Categoria,
            AggiornataIl = ora
        }));

        await db.StoricoClassifica.Where(s => s.Tipo == tipo && s.Data == oggi).ExecuteDeleteAsync(ct);
        db.StoricoClassifica.AddRange(voci
            .Where(v => !string.IsNullOrWhiteSpace(v.Tessera))
            .DistinctBy(v => v.Tessera)
            .Select(v => new StoricoClassifica
            {
                Tipo = tipo, Tessera = Tronca(v.Tessera, 20), Data = oggi,
                Posizione = v.Posizione, Punti = v.Punti
            }));

        await db.SaveChangesAsync(ct);
        await transazione.CommitAsync(ct);
    }

    private static string Tronca(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max];
}
