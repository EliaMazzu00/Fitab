using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Fitab.Contracts;
using Fitab.Core.Abstractions;
using Fitab.Core.Models;

namespace Fitab.Client;

/// <summary>
/// <see cref="IFitabApi"/> sopra la NOSTRA API, non sopra FITAB.
/// <para>
/// L'interfaccia era gia' il confine fra l'app e il backend: cambiandone
/// l'implementazione, cache, pagine e polling dell'app restano gli stessi ma nessuna
/// richiesta parte piu' verso cms.fitab.it.
/// </para>
/// <para>
/// Tessera e codice fiscale nei parametri dei metodi personali vengono ignorati: chi
/// e' l'utente lo dice il token della sessione.
/// </para>
/// </summary>
public sealed class FitabApiRemota(HttpClient http, ServizioAccesso accesso, OpzioniClient opzioni) : IFitabApi
{
    private const int CopieMassime = 300;

    /// <summary>Ultima risposta per URL, per le richieste condizionali (304).</summary>
    private readonly ConcurrentDictionary<string, (string ETag, byte[] Corpo)> _copie = new();

    // --- Contenuti --------------------------------------------------------------

    public async Task<IReadOnlyList<News>> GetNewsAsync(int anno = 0, CancellationToken ct = default) =>
        await GetAsync<List<News>>("news", ct) ?? [];

    public Task<News?> GetNewsAsync(ContenutoId id, CancellationToken ct = default) =>
        GetAsync<News>($"news/{id.Anno}/{id.Progressivo}", ct);

    public async Task<IReadOnlyList<Torneo>> GetCalendarioAsync(
        DateOnly? daData = null, Rilevanza? rilevanza = null, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (daData is not null) query.Add($"da={daData:yyyy-MM-dd}");
        if (rilevanza is not null) query.Add($"rilevanza={rilevanza}");
        var url = query.Count == 0 ? "calendario" : $"calendario?{string.Join('&', query)}";
        return await GetAsync<List<Torneo>>(url, ct) ?? [];
    }

    public Task<Torneo?> GetTorneoAsync(ContenutoId id, CancellationToken ct = default) =>
        GetAsync<Torneo>($"tornei/{id.Anno}/{id.Progressivo}", ct);

    public async Task<IReadOnlyList<Circolo>> GetCircoliAsync(CancellationToken ct = default) =>
        await GetAsync<List<Circolo>>("circoli", ct) ?? [];

    public Task<Circolo?> GetCircoloAsync(int codice, CancellationToken ct = default) =>
        GetAsync<Circolo>($"circoli/{codice}", ct);

    public async Task<IReadOnlyList<Arbitro>> GetArbitriAsync(int anno = 0, CancellationToken ct = default) =>
        await GetAsync<List<Arbitro>>(anno == 0 ? "arbitri" : $"arbitri?anno={anno}", ct) ?? [];

    public async Task<IReadOnlyList<VoceClassifica>> GetClassificaAsync(
        int tipoClassifica, int daPosizione = 1, int? codiceCircolo = null,
        bool escludiFederaliECircolo = false, CancellationToken ct = default)
    {
        var url = $"classifiche/{tipoClassifica}?da={daPosizione}";
        if (codiceCircolo is not null) url += $"&circolo={codiceCircolo}";
        return await GetAsync<List<VoceClassifica>>(url, ct) ?? [];
    }

    // --- Personali --------------------------------------------------------------

    public Task<MiaPosizione?> GetMiaPosizioneAsync(string tessera, string codiceFiscale, CancellationToken ct = default) =>
        GetAsync<MiaPosizione>("me/posizione", ct, personale: true);

    public async Task<IReadOnlyList<Punteggio>> GetPunteggiAsync(
        string tessera, string codiceFiscale, int anno, CancellationToken ct = default) =>
        await GetAsync<List<Punteggio>>($"me/punteggi?anno={anno}", ct, personale: true) ?? [];

    /// <summary>Torneo live di oggi in cui gioca l'utente; null se oggi non gioca.</summary>
    public Task<MiaSerata?> GetMiaSerataAsync(CancellationToken ct = default) =>
        GetAsync<MiaSerata>("me/live", ct, personale: true);

    // --- Live -------------------------------------------------------------------

    public async Task<IReadOnlyList<LiveTorneo>> GetLiveTorneiAsync(string? tessera = null, CancellationToken ct = default) =>
        await GetAsync<List<LiveTorneo>>("live/tornei", ct) ?? [];

    public async Task<IReadOnlyList<LiveTurno>> GetLiveTurniAsync(
        string idTorneo, string? tessera = null, CancellationToken ct = default) =>
        await GetAsync<List<LiveTurno>>($"live/tornei/{Uri.EscapeDataString(idTorneo)}/turni", ct) ?? [];

    public async Task<IReadOnlyList<LiveRiga>> GetLiveClassificaAsync(
        string idTorneo, string turno, string girone, string? tessera = null, CancellationToken ct = default) =>
        await GetAsync<List<LiveRiga>>(
            $"live/tornei/{Uri.EscapeDataString(idTorneo)}/turni/{Uri.EscapeDataString(turno)}/classifica" +
            $"?girone={Uri.EscapeDataString(girone)}", ct) ?? [];

    // --- Tesserato --------------------------------------------------------------

    /// <summary>Accesso senza consenso. L'interfaccia usa <see cref="ServizioAccesso"/> direttamente.</summary>
    public async Task<EsitoLogin> LoginAsync(string tessera, string codiceFiscale, CancellationToken ct = default)
    {
        var (esito, messaggio) = await accesso.AccediAsync(tessera, codiceFiscale, consenso: false, ct);
        if (esito != EsitoAccessoClient.Riuscito || accesso.Profilo is null)
            return EsitoLogin.Fallito(messaggio ?? "Accesso non riuscito.");

        var p = accesso.Profilo;
        return new EsitoLogin
        {
            Riuscito = true,
            Messaggio = p.Nominativo,
            Tesserato = new Tesserato
            {
                Tessera = p.Tessera, CodiceFiscale = "", Nominativo = p.Nominativo, Tipo = p.Tipo,
                IdCircolo = p.IdCircolo, Associazione = p.Associazione, DataValidita = p.DataValidita
            }
        };
    }

    public async Task<ValiditaTessera?> GetValiditaAsync(string tessera, string codiceFiscale, CancellationToken ct = default)
    {
        var p = await GetAsync<ProfiloUtente>("me", ct, personale: true);
        return p is null ? null : new ValiditaTessera
        {
            Valida = true, Associazione = p.Associazione, DataValidita = p.DataValidita
        };
    }

    // --- Allegati (serviti dalla nostra API) ------------------------------------

    public string UrlAllegatoNews(string nomeFile) => UrlAllegato(Percorsi.Allegati.News, nomeFile);
    public string UrlLocandinaTorneo(string nomeFile) => UrlAllegato(Percorsi.Allegati.Locandina, nomeFile);
    public string UrlRisultatiTorneo(string nomeFile) => UrlAllegato(Percorsi.Allegati.Risultati, nomeFile);

    private string UrlAllegato(string tipo, string nome) =>
        new Uri(opzioni.BaseApi, $"api/v1/allegati/{tipo}/{Uri.EscapeDataString(nome)}").ToString();

    // --- Infrastruttura ---------------------------------------------------------

    private async Task<T?> GetAsync<T>(string percorso, CancellationToken ct, bool personale = false)
    {
        var url = $"api/v1/{percorso}";
        var token = await accesso.TokenAsync(ct);
        if (personale && token is null) throw new SessioneScadutaException();

        for (var tentativo = 0; ; tentativo++)
        {
            using var richiesta = new HttpRequestMessage(HttpMethod.Get, url);
            if (token is not null) richiesta.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            // La copia condizionale vale solo per le risposte uguali per tutti.
            var chiaveCopia = token is null ? url : null;
            if (chiaveCopia is not null && _copie.TryGetValue(chiaveCopia, out var copia))
                richiesta.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(copia.ETag));

            using var risposta = await http.SendAsync(richiesta, ct);

            if (risposta.StatusCode == HttpStatusCode.Unauthorized && token is not null && tentativo == 0)
            {
                // Token scaduto in volo: un rinnovo e si riprova una volta.
                token = await accesso.RinnovaAsync(ct) ? await accesso.TokenAsync(ct) : null;
                if (personale && token is null) throw new SessioneScadutaException();
                continue;
            }

            if (risposta.StatusCode == HttpStatusCode.NotModified && chiaveCopia is not null
                && _copie.TryGetValue(chiaveCopia, out var valida))
                return System.Text.Json.JsonSerializer.Deserialize<T>(valida.Corpo, OpzioniClient.Json);

            if (risposta.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return default;

            if (risposta.StatusCode == HttpStatusCode.Forbidden && personale)
                throw new ConsensoRichiestoException();

            risposta.EnsureSuccessStatusCode();

            var corpo = await risposta.Content.ReadAsByteArrayAsync(ct);
            if (chiaveCopia is not null && risposta.Headers.ETag is { } etag)
            {
                if (_copie.Count >= CopieMassime) _copie.Clear();
                _copie[chiaveCopia] = (etag.Tag, corpo);
            }

            return System.Text.Json.JsonSerializer.Deserialize<T>(corpo, OpzioniClient.Json);
        }
    }
}
