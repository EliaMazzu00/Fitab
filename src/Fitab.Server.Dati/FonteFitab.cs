using System.Collections.Concurrent;
using Fitab.Core.Abstractions;
using Fitab.Server.Dati.Entita;
using Microsoft.Extensions.Logging;

namespace Fitab.Server.Dati;

/// <summary>Corsia verso FITAB: la classifica nazionale non deve fermare il live.</summary>
public enum Corsia
{
    /// <summary>Live, news, calendario, circoli, accessi: risposte sotto il secondo.</summary>
    Veloce,

    /// <summary>Classifica nazionale non filtrata: ~24 secondi a pagina.</summary>
    Lenta
}

/// <summary>FITAB non risponde e non abbiamo una copia da mostrare.</summary>
public sealed class FonteNonDisponibileException(string messaggio, Exception? interna = null)
    : Exception(messaggio, interna);

/// <summary>
/// Unico punto da cui il server parla con FITAB.
/// <list type="bullet">
/// <item>al massimo una richiesta per corsia alla volta, con una piccola pausa fra
/// una e l'altra: il server non e' nostro;</item>
/// <item>un tentativo in piu' sugli errori transitori;</item>
/// <item>lettura "di passaggio" (<see cref="OttieniAsync{T}"/>): se un documento manca
/// o e' vecchio lo si scarica, e richieste uguali contemporanee ne fanno una sola;</item>
/// <item>dopo un errore, la stessa chiave non si ritenta per un minuto.</item>
/// </list>
/// </summary>
public sealed class FonteFitab(
    IFitabApi api, Archivio archivio, TimeProvider tempo, ILogger<FonteFitab> log)
{
    private static readonly TimeSpan Pausa = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan AttesaDopoErrore = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _veloce = new(1, 1);
    private readonly SemaphoreSlim _lenta = new(1, 1);
    private DateTimeOffset _ultimaVeloce, _ultimaLenta;

    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _inVolo = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _erroriRecenti = new();

    /// <summary>Accesso diretto all'API FITAB, per chi deve costruire URL o simili.</summary>
    public IFitabApi Api => api;

    /// <summary>Esegue una chiamata a FITAB rispettando corsia, pausa e tentativi.</summary>
    public async Task<T> ChiamaAsync<T>(
        Corsia corsia, Func<IFitabApi, CancellationToken, Task<T>> chiamata, CancellationToken ct)
    {
        var semaforo = corsia == Corsia.Veloce ? _veloce : _lenta;
        await semaforo.WaitAsync(ct);
        try
        {
            for (var tentativo = 1; ; tentativo++)
            {
                var ultima = corsia == Corsia.Veloce ? _ultimaVeloce : _ultimaLenta;
                var attesa = ultima + Pausa - tempo.GetUtcNow();
                if (attesa > TimeSpan.Zero) await Task.Delay(attesa, ct);

                try
                {
                    return await chiamata(api, ct);
                }
                catch (Exception ex) when (tentativo == 1 && ETransitorio(ex) && !ct.IsCancellationRequested)
                {
                    log.LogInformation("FITAB: errore transitorio ({Tipo}), ritento", ex.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                }
                finally
                {
                    if (corsia == Corsia.Veloce) _ultimaVeloce = tempo.GetUtcNow();
                    else _ultimaLenta = tempo.GetUtcNow();
                }
            }
        }
        finally
        {
            semaforo.Release();
        }
    }

    /// <summary>Scarica e salva. Restituisce vero se il documento e' cambiato.</summary>
    public async Task<bool> AggiornaAsync<T>(
        string chiave, Func<IFitabApi, CancellationToken, Task<T>> scarica,
        Corsia corsia, CancellationToken ct)
    {
        try
        {
            var valore = await ChiamaAsync(corsia, scarica, ct);
            var cambiato = await archivio.ScriviAsync(chiave, valore, ct);
            _erroriRecenti.TryRemove(chiave, out _);
            return cambiato;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _erroriRecenti[chiave] = tempo.GetUtcNow();
            await archivio.RegistraErroreAsync(chiave, Descrivi(ex), CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Restituisce il documento, scaricandolo se manca o se e' piu' vecchio di
    /// <paramref name="validita"/>. Se FITAB non risponde e una copia c'e', si usa
    /// quella: meglio un dato vecchio che un errore.
    /// </summary>
    public async Task<Documento> OttieniAsync<T>(
        string chiave, TimeSpan validita,
        Func<IFitabApi, CancellationToken, Task<T>> scarica,
        Corsia corsia, CancellationToken ct)
    {
        var doc = await archivio.LeggiGrezzoAsync(chiave, ct);
        var ora = tempo.GetUtcNow();

        if (doc is not null && ora - doc.VerificatoIl < validita) return doc;

        var erroreRecente = _erroriRecenti.TryGetValue(chiave, out var quando)
                            && ora - quando < AttesaDopoErrore;

        if (erroreRecente)
            return doc ?? throw new FonteNonDisponibileException("FITAB non risponde, riprova fra poco.");

        try
        {
            // Richieste uguali contemporanee: una sola chiamata a FITAB. Il token del
            // chiamante non la interrompe, perche' il risultato serve anche agli altri.
            Lazy<Task<bool>>? mio = null;
            var lavoro = _inVolo.GetOrAdd(chiave, _ => mio = new Lazy<Task<bool>>(() =>
                AggiornaAsync(chiave, scarica, corsia, CancellationToken.None)));

            if (ReferenceEquals(lavoro, mio))
            {
                // Chi ha avviato il lavoro lo toglie dall'elenco quando finisce,
                // anche se nel frattempo il chiamante ha rinunciato ad aspettare.
                _ = lavoro.Value.ContinueWith(
                    _ => _inVolo.TryRemove(new KeyValuePair<string, Lazy<Task<bool>>>(chiave, lavoro)),
                    TaskScheduler.Default);
            }

            await lavoro.Value.WaitAsync(ct);

            return await archivio.LeggiGrezzoAsync(chiave, ct)
                   ?? throw new FonteNonDisponibileException("Documento non salvato.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not FonteNonDisponibileException)
        {
            if (doc is not null) return doc;

            log.LogWarning(ex, "FITAB non disponibile per {Chiave}", chiave);
            throw new FonteNonDisponibileException("FITAB non risponde, riprova fra poco.", ex);
        }
    }

    private static bool ETransitorio(Exception ex) =>
        ex is HttpRequestException or TimeoutException or TaskCanceledException;

    public static string Descrivi(Exception ex) => ex switch
    {
        TaskCanceledException or TimeoutException => "Timeout di FITAB.",
        HttpRequestException h => $"Errore HTTP {(int?)h.StatusCode}",
        _ => ex.GetType().Name + ": " + ex.Message
    };
}
