using Fitab.Core.Models;
using Fitab.Server.Dati;

namespace Fitab.Server.Sync.Lavori;

/// <summary>News, calendario da oggi: cambiano piu' volte al giorno.</summary>
public sealed class LavoroNewsCalendario(FonteFitab fonte) : Lavoro
{
    public override string Nome => "news-calendario";
    public override TimeSpan Intervallo => TimeSpan.FromMinutes(15);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        await fonte.AggiornaAsync(Chiavi.News, (a, c) => a.GetNewsAsync(0, c), Corsia.Veloce, ct);
        await fonte.AggiornaAsync(Chiavi.Calendario, (a, c) => a.GetCalendarioAsync(null, null, c), Corsia.Veloce, ct);
    }
}

/// <summary>Calendario degli ultimi due anni e mezzo: il passato cambia di rado.</summary>
public sealed class LavoroCalendarioStorico(FonteFitab fonte, TimeProvider tempo) : Lavoro
{
    public override string Nome => "calendario-storico";
    public override TimeSpan Intervallo => TimeSpan.FromHours(6);

    public override Task EseguiAsync(CancellationToken ct)
    {
        var da = Politiche.InizioStorico(Politiche.OggiItalia(tempo));
        return fonte.AggiornaAsync(Chiavi.CalendarioStorico,
            (a, c) => a.GetCalendarioAsync(da, null, c), Corsia.Veloce, ct);
    }
}

/// <summary>Circoli e arbitri: anagrafiche, una volta al giorno.</summary>
public sealed class LavoroAnagrafiche(FonteFitab fonte) : Lavoro
{
    public override string Nome => "anagrafiche";
    public override TimeSpan Intervallo => TimeSpan.FromHours(24);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        await fonte.AggiornaAsync(Chiavi.Circoli, (a, c) => a.GetCircoliAsync(c), Corsia.Veloce, ct);
        await fonte.AggiornaAsync(Chiavi.Arbitri(0), (a, c) => a.GetArbitriAsync(0, c), Corsia.Veloce, ct);
    }
}

/// <summary>
/// Classifiche di tutti i circoli, generale e anno in corso. Filtrate per circolo
/// rispondono sotto il secondo: ~150 chiamate l'ora, distribuite sulla corsia veloce.
/// </summary>
public sealed class LavoroClassificheCircoli(
    FonteFitab fonte, Archivio archivio, TimeProvider tempo, ILogger<LavoroClassificheCircoli> log) : Lavoro
{
    public override string Nome => "classifiche-circoli";
    public override TimeSpan Intervallo => TimeSpan.FromHours(1);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var circoli = await archivio.LeggiAsync<List<Circolo>>(Chiavi.Circoli, ct);
        // Le anagrafiche non sono ancora arrivate (primo avvio): errore, cosi si riprova a breve.
        if (circoli is null) throw new InvalidOperationException("Elenco circoli non ancora disponibile.");

        var errori = 0;
        foreach (var tipo in Politiche.TipiClassificaAttivi(Politiche.OggiItalia(tempo)))
        foreach (var circolo in circoli.Valore)
        {
            for (var da = 1; ; da += Politiche.VociPerPagina)
            {
                var pagina = da;
                List<VoceClassifica> voci = [];
                try
                {
                    await fonte.AggiornaAsync(Chiavi.Classifica(tipo, circolo.Codice, pagina), async (a, c) =>
                    {
                        voci = [.. await a.GetClassificaAsync(tipo, pagina, circolo.Codice, false, c)];
                        return voci;
                    }, Corsia.Veloce, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // Un circolo che inciampa non deve fermare gli altri settanta.
                    errori++;
                    log.LogDebug(ex, "Classifica {Tipo} del circolo {Circolo} non scaricata", tipo, circolo.Codice);
                    break;
                }

                if (voci.Count < Politiche.VociPerPagina) break;
            }
        }

        if (errori > circoli.Valore.Count)
            throw new InvalidOperationException($"{errori} classifiche di circolo non scaricate.");
    }
}
