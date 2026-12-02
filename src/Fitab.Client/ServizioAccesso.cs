using System.Net;
using System.Net.Http.Json;
using Fitab.Contracts;

namespace Fitab.Client;

public enum EsitoAccessoClient { Riuscito, CredenzialiNonValide, TroppiTentativi, ServerNonRaggiungibile }

/// <summary>
/// Sessione verso la nostra API.
/// <para>
/// Il token d'accesso (15 minuti) sta solo in memoria. Quando scade si rinnova col
/// token di rinnovo, che ruota a ogni uso: nell'app e' salvato nell'archivio cifrato,
/// sul web e' un cookie HttpOnly che il codice non puo' leggere.
/// </para>
/// </summary>
public sealed class ServizioAccesso(IHttpClientFactory http, OpzioniClient opzioni, IDepositoRinnovo deposito)
{
    public const string ClientHttp = "fitab-auth";

    private readonly SemaphoreSlim _rinnovo = new(1, 1);
    private string? _tokenAccesso;
    private DateTimeOffset _scadeIl;

    public ProfiloUtente? Profilo { get; private set; }

    /// <summary>La sessione e' finita (rinnovo rifiutato): l'interfaccia torna "non autenticato".</summary>
    public event Action? SessioneTerminata;

    /// <summary>Il profilo e' cambiato (accesso, consenso, rinnovo).</summary>
    public event Action<ProfiloUtente?>? ProfiloCambiato;

    public async Task<(EsitoAccessoClient Esito, string? Messaggio)> AccediAsync(
        string tessera, string codiceFiscale, bool consenso, CancellationToken ct = default)
    {
        try
        {
            using var richiesta = Richiesta(HttpMethod.Post, "auth/accesso", new RichiestaAccesso
            {
                Tessera = tessera, CodiceFiscale = codiceFiscale,
                Consenso = consenso, Dispositivo = opzioni.Dispositivo
            });

            using var risposta = await Client().SendAsync(richiesta, ct);
            if (risposta.IsSuccessStatusCode)
            {
                await ApplicaAsync(await risposta.Content.ReadFromJsonAsync<RispostaSessione>(OpzioniClient.Json, ct));
                return (EsitoAccessoClient.Riuscito, null);
            }

            return risposta.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => (EsitoAccessoClient.TroppiTentativi,
                    "Troppi tentativi. Riprova fra qualche minuto."),
                HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest => (EsitoAccessoClient.CredenzialiNonValide,
                    "Tessera o codice fiscale non validi."),
                _ => (EsitoAccessoClient.ServerNonRaggiungibile, "Il server non risponde. Riprova fra poco.")
            };
        }
        catch (HttpRequestException)
        {
            return (EsitoAccessoClient.ServerNonRaggiungibile, "Non riesco a contattare il server. Controlla la connessione.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (EsitoAccessoClient.ServerNonRaggiungibile, "Il server non ha risposto in tempo.");
        }
    }

    /// <summary>
    /// Token d'accesso valido, rinnovato se in scadenza. Null se non c'e' sessione.
    /// </summary>
    public async Task<string?> TokenAsync(CancellationToken ct = default)
    {
        if (_tokenAccesso is not null && _scadeIl - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(60))
            return _tokenAccesso;

        if (Profilo is null && _tokenAccesso is null && !_ripristinabile) return null;

        return await RinnovaAsync(ct) ? _tokenAccesso : null;
    }

    private bool _ripristinabile;

    /// <summary>All'avvio: c'era una sessione? Il primo rinnovo lo dira'.</summary>
    public void SegnaRipristinabile(ProfiloUtente? profiloSalvato)
    {
        _ripristinabile = true;
        Profilo = profiloSalvato;
    }

    /// <summary>Rinnova la sessione. Falso se il server l'ha rifiutata o non risponde.</summary>
    public async Task<bool> RinnovaAsync(CancellationToken ct = default)
    {
        await _rinnovo.WaitAsync(ct);
        try
        {
            // Un'altra richiesta l'ha appena rinnovata mentre aspettavamo.
            if (_tokenAccesso is not null && _scadeIl - DateTimeOffset.UtcNow > TimeSpan.FromSeconds(60))
                return true;

            var salvato = await deposito.LeggiAsync();
            if (opzioni.Dispositivo == TipoDispositivo.App && string.IsNullOrEmpty(salvato))
            {
                _ripristinabile = false;
                return false;
            }

            using var richiesta = Richiesta(HttpMethod.Post, "auth/rinnovo", new RichiestaRinnovo { TokenRinnovo = salvato });

            HttpResponseMessage risposta;
            try
            {
                risposta = await Client().SendAsync(richiesta, ct);
            }
            catch (HttpRequestException)
            {
                return false; // offline: la sessione resta, si riprovera'
            }

            using (risposta)
            {
                if (risposta.StatusCode == HttpStatusCode.Unauthorized)
                {
                    await TerminaAsync();
                    return false;
                }

                if (!risposta.IsSuccessStatusCode) return false;

                await ApplicaAsync(await risposta.Content.ReadFromJsonAsync<RispostaSessione>(OpzioniClient.Json, ct));
                return true;
            }
        }
        finally
        {
            _rinnovo.Release();
        }
    }

    public async Task EsciAsync()
    {
        try
        {
            using var richiesta = Richiesta(HttpMethod.Post, "auth/uscita",
                new RichiestaRinnovo { TokenRinnovo = await deposito.LeggiAsync() });
            using var _ = await Client().SendAsync(richiesta);
        }
        catch (Exception)
        {
            // Anche senza rete si esce: la sessione sul server scadra' da sola.
        }

        await TerminaAsync(notifica: false);
    }

    public async Task<ProfiloUtente?> ConcediConsensoAsync(string codiceFiscale, CancellationToken ct = default) =>
        await ChiamataPersonaleAsync(HttpMethod.Put, "me/consenso", new RichiestaConsenso { CodiceFiscale = codiceFiscale }, ct);

    public async Task<ProfiloUtente?> RevocaConsensoAsync(CancellationToken ct = default) =>
        await ChiamataPersonaleAsync<object>(HttpMethod.Delete, "me/consenso", null, ct);

    /// <summary>Elimina l'account sul server: sessioni, consenso e dati personali.</summary>
    public async Task<bool> EliminaAccountAsync(CancellationToken ct = default)
    {
        var token = await TokenAsync(ct);
        if (token is null) return false;

        using var richiesta = Richiesta<object>(HttpMethod.Delete, "me", null);
        richiesta.Headers.Authorization = new("Bearer", token);
        using var risposta = await Client().SendAsync(richiesta, ct);
        if (!risposta.IsSuccessStatusCode) return false;

        await TerminaAsync(notifica: false);
        return true;
    }

    private async Task<ProfiloUtente?> ChiamataPersonaleAsync<T>(HttpMethod metodo, string percorso, T? corpo, CancellationToken ct)
    {
        var token = await TokenAsync(ct) ?? throw new SessioneScadutaException();

        using var richiesta = Richiesta(metodo, percorso, corpo);
        richiesta.Headers.Authorization = new("Bearer", token);
        using var risposta = await Client().SendAsync(richiesta, ct);

        if (risposta.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.TooManyRequests) return null;
        risposta.EnsureSuccessStatusCode();

        var profilo = await risposta.Content.ReadFromJsonAsync<ProfiloUtente>(OpzioniClient.Json, ct);
        Profilo = profilo;
        ProfiloCambiato?.Invoke(profilo);
        return profilo;
    }

    private async Task ApplicaAsync(RispostaSessione? sessione)
    {
        if (sessione is null) return;

        _tokenAccesso = sessione.TokenAccesso;
        _scadeIl = sessione.ScadeIl;
        _ripristinabile = true;
        if (sessione.TokenRinnovo is not null) await deposito.ScriviAsync(sessione.TokenRinnovo);

        Profilo = sessione.Profilo;
        ProfiloCambiato?.Invoke(Profilo);
    }

    private async Task TerminaAsync(bool notifica = true)
    {
        _tokenAccesso = null;
        _ripristinabile = false;
        Profilo = null;
        await deposito.ScriviAsync(null);
        ProfiloCambiato?.Invoke(null);
        if (notifica) SessioneTerminata?.Invoke();
    }

    private HttpClient Client() => http.CreateClient(ClientHttp);

    private HttpRequestMessage Richiesta<T>(HttpMethod metodo, string percorso, T? corpo)
    {
        var richiesta = new HttpRequestMessage(metodo, $"api/v1/{percorso}");
        if (corpo is not null) richiesta.Content = JsonContent.Create(corpo, options: OpzioniClient.Json);
        opzioni.PreparaRichiestaAuth?.Invoke(richiesta);
        return richiesta;
    }
}
