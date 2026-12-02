using System.Text.Json;
using Fitab.Client;
using Fitab.Contracts;
using Fitab.Core.Models;

namespace Fitab.UI.Servizi;

/// <summary>
/// Tesserato attualmente autenticato, se c'e'.
/// <para>
/// Dalla 3.0 l'accesso passa dal nostro server: tessera e codice fiscale si inviano
/// una volta sola, poi la sessione vive di token. Sul dispositivo resta il profilo
/// (nome, circolo) per disegnare subito l'interfaccia all'avvio, mai il codice fiscale.
/// </para>
/// <para>
/// Nessuna funzione e' preclusa a chi non accede: la consultazione resta completa.
/// </para>
/// </summary>
public sealed class SessioneUtente
{
    private const string ChiaveProfilo = "fitab.profilo";

    /// <summary>Chiave della 2.x: conteneva anche il codice fiscale in chiaro (cifrato dal sistema).</summary>
    private const string ChiaveVersione2 = "fitab.tesserato";

    private readonly IArchivioSicuro _archivio;
    private readonly ServizioAccesso _accesso;
    private ProfiloUtente? _profilo;

    public SessioneUtente(IArchivioSicuro archivio, ServizioAccesso accesso)
    {
        _archivio = archivio;
        _accesso = accesso;

        _accesso.ProfiloCambiato += p => _ = ImpostaAsync(p);
        _accesso.SessioneTerminata += () => _ = ImpostaAsync(null);
    }

    public Tesserato? Attuale { get; private set; }

    public bool Autenticato => Attuale is not null;

    /// <summary>Vero se il server conserva il codice fiscale (punteggi e posizione completa).</summary>
    public bool Consenso => _profilo?.Consenso == true;

    public string? Tessera => Attuale?.Tessera;

    /// <summary>
    /// Sempre vuoto: il codice fiscale non resta sul dispositivo. Esiste solo perche'
    /// le pagine lo passano ai metodi di <c>FitabData</c>, che lo ignorano.
    /// </summary>
    public string? CodiceFiscale => Attuale is null ? null : "";

    public event Action? Cambiata;

    /// <summary>Da chiamare all'avvio, prima di mostrare l'interfaccia.</summary>
    public async Task RipristinaAsync()
    {
        try
        {
            var json = await _archivio.LeggiAsync(ChiaveProfilo);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var profilo = JsonSerializer.Deserialize<ProfiloUtente>(json, OpzioniClient.Json);
                _accesso.SegnaRipristinabile(profilo);
                Applica(profilo);

                // Il rinnovo conferma la sessione in background: se il server la rifiuta,
                // l'evento SessioneTerminata riporta l'interfaccia a "non autenticato".
                _ = _accesso.RinnovaAsync();
                return;
            }

            await MigraDallaVersione2Async();
        }
        catch (Exception)
        {
            // Dato illeggibile: si riparte da non autenticati senza disturbare l'utente.
            await _archivio.RimuoviAsync(ChiaveProfilo);
        }
    }

    /// <summary>
    /// Chi aveva fatto l'accesso con la 2.x ha tessera e codice fiscale salvati sul
    /// telefono: li si usa una volta per aprire la sessione sul server (senza consenso:
    /// non lo ha mai dato) e poi si cancellano.
    /// </summary>
    private async Task MigraDallaVersione2Async()
    {
        var vecchio = await _archivio.LeggiAsync(ChiaveVersione2);
        if (string.IsNullOrWhiteSpace(vecchio)) return;

        try
        {
            var t = JsonSerializer.Deserialize<Tesserato>(vecchio);
            if (t is not null)
                await _accesso.AccediAsync(t.Tessera, t.CodiceFiscale, consenso: false);
        }
        finally
        {
            await _archivio.RimuoviAsync(ChiaveVersione2);
        }
    }

    public async Task<(bool Riuscito, string? Errore)> AccediAsync(string tessera, string codiceFiscale, bool consenso)
    {
        var (esito, messaggio) = await _accesso.AccediAsync(tessera, codiceFiscale, consenso);
        return (esito == EsitoAccessoClient.Riuscito, messaggio);
    }

    public Task EsciAsync() => _accesso.EsciAsync();

    /// <summary>Il codice fiscale va reinserito: il server lo verifica con FITAB prima di salvarlo.</summary>
    public async Task<bool> ConcediConsensoAsync(string codiceFiscale) =>
        await _accesso.ConcediConsensoAsync(codiceFiscale) is not null;

    public async Task RevocaConsensoAsync() => await _accesso.RevocaConsensoAsync();

    public Task<bool> EliminaAccountAsync() => _accesso.EliminaAccountAsync();

    private async Task ImpostaAsync(ProfiloUtente? profilo)
    {
        Applica(profilo);

        if (profilo is null)
            await _archivio.RimuoviAsync(ChiaveProfilo);
        else
            await _archivio.ScriviAsync(ChiaveProfilo, JsonSerializer.Serialize(profilo, OpzioniClient.Json));
    }

    private void Applica(ProfiloUtente? profilo)
    {
        _profilo = profilo;
        Attuale = profilo is null ? null : new Tesserato
        {
            Tessera = profilo.Tessera,
            CodiceFiscale = "",
            Nominativo = profilo.Nominativo,
            Tipo = profilo.Tipo,
            IdCircolo = profilo.IdCircolo,
            Associazione = profilo.Associazione,
            DataValidita = profilo.DataValidita
        };
        Cambiata?.Invoke();
    }
}
