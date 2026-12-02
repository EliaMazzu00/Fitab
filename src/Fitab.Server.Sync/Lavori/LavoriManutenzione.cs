using Fitab.Contracts;
using Fitab.Core.Models;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Sync.Lavori;

/// <summary>
/// Posizione e punteggi degli utenti che hanno dato il consenso, una volta al giorno.
/// Cosi' l'app li trova gia' pronti e, in fase 2, le notifiche personali hanno una base.
/// </summary>
public sealed class LavoroDatiPersonali(
    FonteFitab fonte,
    IDbContextFactory<FitabDb> fabbrica,
    CifraturaDatiPersonali cifratura,
    TimeProvider tempo,
    ILogger<LavoroDatiPersonali> log) : Lavoro
{
    public override string Nome => "dati-personali";
    public override TimeSpan Intervallo => TimeSpan.FromHours(24);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        List<(int Id, string Tessera, string Cifrato)> utenti;
        await using (var db = await fabbrica.CreateDbContextAsync(ct))
        {
            utenti = (await db.Utenti
                    .Where(u => u.CodiceFiscaleCifrato != null && u.ConsensoVersione == Consenso.VersioneCorrente)
                    .Select(u => new { u.Id, u.Tessera, u.CodiceFiscaleCifrato })
                    .ToListAsync(ct))
                .Select(u => (u.Id, u.Tessera, u.CodiceFiscaleCifrato!))
                .ToList();
        }

        var anno = Politiche.OggiItalia(tempo).Year;
        foreach (var (id, tessera, cifrato) in utenti)
        {
            try
            {
                var cf = cifratura.DecifraCodiceFiscale(cifrato);
                var posizione = await fonte.ChiamaAsync(Corsia.Veloce,
                    (a, c) => a.GetMiaPosizioneAsync(tessera, cf, c), ct);
                var punteggi = await fonte.ChiamaAsync(Corsia.Veloce,
                    (a, c) => a.GetPunteggiAsync(tessera, cf, anno, c), ct);

                await SalvaAsync(id, "posizione", posizione, ct);
                await SalvaAsync(id, $"punteggi:{anno}", punteggi, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Mai il codice fiscale nei log: solo l'id interno.
                log.LogInformation("Dati personali dell'utente {Utente} non aggiornati: {Errore}",
                    id, FonteFitab.Descrivi(ex));
            }

            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    private async Task SalvaAsync<T>(int utenteId, string chiave, T valore, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(valore, Archivio.Json);
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var riga = await db.DatiPersonali.FindAsync([utenteId, chiave], ct);
        if (riga is null)
            db.DatiPersonali.Add(new DatoPersonale
            {
                UtenteId = utenteId, Chiave = chiave, Json = json, AggiornatoIl = tempo.GetUtcNow()
            });
        else
        {
            riga.Json = json;
            riga.AggiornatoIl = tempo.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Scarica in anticipo i PDF citati da news e calendario, cosi' la prima apertura
/// dall'app e' immediata. Quelli che mancano si scaricano comunque su richiesta.
/// </summary>
public sealed class LavoroAllegati(
    Archivio archivio, ArchivioAllegati allegati, ILogger<LavoroAllegati> log) : Lavoro
{
    public override string Nome => "allegati";
    public override TimeSpan Intervallo => TimeSpan.FromHours(1);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var richiesti = new List<(string Tipo, string Nome)>();

        var news = await archivio.LeggiAsync<List<News>>(Chiavi.News, ct)
            ?? throw new InvalidOperationException("News non ancora disponibili.");
        richiesti.AddRange(news.Valore
            .Where(n => !string.IsNullOrWhiteSpace(n.Allegato))
            .Select(n => (Percorsi.Allegati.News, n.Allegato!)));

        foreach (var chiave in new[] { Chiavi.Calendario, Chiavi.CalendarioStorico })
        {
            var tornei = await archivio.LeggiAsync<List<Torneo>>(chiave, ct);
            foreach (var t in tornei?.Valore ?? [])
            {
                if (!string.IsNullOrWhiteSpace(t.Locandina))
                    richiesti.Add((Percorsi.Allegati.Locandina, t.Locandina!));
                if (!string.IsNullOrWhiteSpace(t.LinkRisultati))
                    richiesti.Add((Percorsi.Allegati.Risultati, t.LinkRisultati!));
            }
        }

        foreach (var (tipo, nome) in richiesti.Distinct())
        {
            try
            {
                await allegati.OttieniAsync(tipo, nome, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogInformation("Allegato {Tipo}/{Nome} non scaricato: {Errore}", tipo, nome, FonteFitab.Descrivi(ex));
            }
        }
    }
}

/// <summary>
/// Pulizia e conservazione dei dati: eventi vecchi, sessioni scadute, tentativi di
/// accesso e, per chi non usa l'app da un anno, codice fiscale e dati personali.
/// </summary>
public sealed class LavoroPulizia(
    IDbContextFactory<FitabDb> fabbrica, TimeProvider tempo, ILogger<LavoroPulizia> log) : Lavoro
{
    public override string Nome => "pulizia";
    public override TimeSpan Intervallo => TimeSpan.FromHours(24);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var ora = tempo.GetUtcNow();
        await using var db = await fabbrica.CreateDbContextAsync(ct);

        var eventi = await db.Eventi.Where(e => e.CreatoIl < ora.AddDays(-30)).ExecuteDeleteAsync(ct);
        var tentativi = await db.TentativiAccesso.Where(t => t.Momento < ora.AddDays(-7)).ExecuteDeleteAsync(ct);
        var sessioni = await db.Sessioni
            .Where(s => s.ScadeIl < ora.AddDays(-7) || s.RevocataIl < ora.AddDays(-7))
            .ExecuteDeleteAsync(ct);

        var limite = ora.AddYears(-1);
        var inattivi = await db.Utenti
            .Where(u => u.UltimoAccesso < limite && u.CodiceFiscaleCifrato != null)
            .Select(u => u.Id).ToListAsync(ct);

        if (inattivi.Count > 0)
        {
            await db.DatiPersonali.Where(d => inattivi.Contains(d.UtenteId)).ExecuteDeleteAsync(ct);
            await db.Utenti.Where(u => inattivi.Contains(u.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.CodiceFiscaleCifrato, (string?)null)
                .SetProperty(u => u.ConsensoVersione, (int?)null)
                .SetProperty(u => u.ConsensoIl, (DateTimeOffset?)null), ct);
        }

        log.LogInformation(
            "Pulizia: {Eventi} eventi, {Tentativi} tentativi, {Sessioni} sessioni, {Inattivi} utenti inattivi",
            eventi, tentativi, sessioni, inattivi.Count);
    }
}

/// <summary>
/// Controllo di salute dei dati: se FITAB cambia formato, i documenti principali si
/// svuotano o restano fermi. Il lavoro fallisce e lo stato lo mostra.
/// </summary>
public sealed class LavoroSonda(Archivio archivio, TimeProvider tempo) : Lavoro
{
    public override string Nome => "sonda";
    public override TimeSpan Intervallo => TimeSpan.FromHours(1);

    public override async Task EseguiAsync(CancellationToken ct)
    {
        var problemi = new List<string>();
        var ora = tempo.GetUtcNow();

        async Task Controlla<T>(string chiave, TimeSpan eta, Func<T, bool> valido)
        {
            var doc = await archivio.LeggiAsync<T>(chiave, ct);
            if (doc is null) problemi.Add($"{chiave}: assente");
            else if (ora - doc.VerificatoIl > eta) problemi.Add($"{chiave}: fermo dal {doc.VerificatoIl:g}");
            else if (!valido(doc.Valore)) problemi.Add($"{chiave}: contenuto non valido");
        }

        await Controlla<List<News>>(Chiavi.News, TimeSpan.FromHours(2), l => l.Count > 0);
        await Controlla<List<Circolo>>(Chiavi.Circoli, TimeSpan.FromDays(2),
            l => l.Count > 10 && l.All(c => !c.DoveGioca.Contains("display:none", StringComparison.OrdinalIgnoreCase)));
        await Controlla<List<Torneo>>(Chiavi.CalendarioStorico, TimeSpan.FromHours(13), l => l.Count > 0);
        await Controlla<List<LiveTorneo>>(Chiavi.LiveTornei, TimeSpan.FromMinutes(30), _ => true);

        if (problemi.Count > 0)
            throw new InvalidOperationException(string.Join("; ", problemi));
    }
}
