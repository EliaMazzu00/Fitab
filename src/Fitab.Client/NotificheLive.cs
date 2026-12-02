using Fitab.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Fitab.Client;

/// <summary>
/// Avvisi in tempo reale dal server: "il torneo X e' cambiato". I dati si rileggono
/// poi con le normali GET. Se il hub non e' raggiungibile non succede niente di
/// grave: il polling della schermata live continua per conto suo.
/// </summary>
public sealed class NotificheLive(OpzioniClient opzioni, ServizioAccesso accesso) : IAsyncDisposable
{
    private readonly SemaphoreSlim _avvio = new(1, 1);
    private readonly Dictionary<string, List<Func<Task>>> _ascoltatori = [];
    private HubConnection? _connessione;

    /// <summary>Segue un torneo. Disporre il risultato per smettere.</summary>
    public async Task<IAsyncDisposable> SeguiAsync(string idTorneo, Func<Task> suCambio)
    {
        lock (_ascoltatori)
        {
            if (!_ascoltatori.TryGetValue(idTorneo, out var lista))
                _ascoltatori[idTorneo] = lista = [];
            lista.Add(suCambio);
        }

        try
        {
            var c = await ConnessioneAsync();
            if (c is not null) await c.InvokeAsync(HubLive.Segui, idTorneo);
        }
        catch (Exception)
        {
            // Hub non disponibile: resta il polling.
        }

        return new Iscrizione(this, idTorneo, suCambio);
    }

    private async Task LasciaAsync(string idTorneo, Func<Task> suCambio)
    {
        bool ultimo;
        lock (_ascoltatori)
        {
            if (!_ascoltatori.TryGetValue(idTorneo, out var lista)) return;
            lista.Remove(suCambio);
            ultimo = lista.Count == 0;
            if (ultimo) _ascoltatori.Remove(idTorneo);
        }

        if (ultimo && _connessione?.State == HubConnectionState.Connected)
        {
            try
            {
                await _connessione.InvokeAsync(HubLive.Lascia, idTorneo);
            }
            catch (Exception)
            {
                // ignorata
            }
        }
    }

    private async Task<HubConnection?> ConnessioneAsync()
    {
        await _avvio.WaitAsync();
        try
        {
            if (_connessione is null)
            {
                _connessione = new HubConnectionBuilder()
                    .WithUrl(new Uri(opzioni.BaseApi, Percorsi.HubLive.TrimStart('/')), o =>
                    {
                        o.AccessTokenProvider = () => accesso.TokenAsync();
                    })
                    .WithAutomaticReconnect()
                    .Build();

                _connessione.On<string>(HubLive.Cambiato, AvvisaAsync);

                // Dopo una riconnessione il server non ricorda i gruppi: ci si reiscrive.
                _connessione.Reconnected += async _ =>
                {
                    string[] tornei;
                    lock (_ascoltatori) tornei = [.. _ascoltatori.Keys];
                    foreach (var t in tornei) await _connessione.InvokeAsync(HubLive.Segui, t);
                };
            }

            if (_connessione.State == HubConnectionState.Disconnected)
                await _connessione.StartAsync();

            return _connessione.State == HubConnectionState.Connected ? _connessione : null;
        }
        finally
        {
            _avvio.Release();
        }
    }

    private async Task AvvisaAsync(string idTorneo)
    {
        Func<Task>[] da;
        lock (_ascoltatori)
            da = _ascoltatori.TryGetValue(idTorneo, out var lista) ? [.. lista] : [];

        foreach (var f in da)
        {
            try
            {
                await f();
            }
            catch (Exception)
            {
                // Un ascoltatore che fallisce non ferma gli altri.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connessione is not null) await _connessione.DisposeAsync();
    }

    private sealed class Iscrizione(NotificheLive padre, string idTorneo, Func<Task> suCambio) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(padre.LasciaAsync(idTorneo, suCambio));
    }
}
