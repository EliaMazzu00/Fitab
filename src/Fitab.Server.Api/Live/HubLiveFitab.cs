using System.Text.RegularExpressions;
using Fitab.Contracts;
using Fitab.Server.Dati;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Api.Live;

/// <summary>
/// Hub del live. Il client segue un torneo e riceve un avviso quando cambia qualcosa;
/// i dati veri li rilegge con una GET, cosi' il hub non trasporta mai dati personali
/// e i client che non riescono a usarlo continuano a funzionare col polling.
/// </summary>
public sealed partial class HubLiveFitab : Hub
{
    private const int TorneiMassimi = 5;

    [GeneratedRegex(@"^[A-Za-z0-9\-]{1,64}$")]
    private static partial Regex SchemaId();

    public async Task Segui(string idTorneo)
    {
        if (!SchemaId().IsMatch(idTorneo)) throw new HubException("Torneo non valido.");

        var seguiti = (HashSet<string>)Context.Items.GetOrAdd("seguiti", () => new HashSet<string>());
        lock (seguiti)
        {
            if (!seguiti.Contains(idTorneo) && seguiti.Count >= TorneiMassimi)
                throw new HubException("Troppi tornei seguiti.");
            seguiti.Add(idTorneo);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, Gruppo(idTorneo));
    }

    public async Task Lascia(string idTorneo)
    {
        if (!SchemaId().IsMatch(idTorneo)) return;

        if (Context.Items.TryGetValue("seguiti", out var v) && v is HashSet<string> seguiti)
            lock (seguiti) seguiti.Remove(idTorneo);

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, Gruppo(idTorneo));
    }

    public static string Gruppo(string idTorneo) => $"torneo:{idTorneo}";
}

internal static class DizionarioExtensions
{
    public static object GetOrAdd(this IDictionary<object, object?> d, object chiave, Func<object> crea)
    {
        lock (d)
        {
            if (d.TryGetValue(chiave, out var v) && v is not null) return v;
            var nuovo = crea();
            d[chiave] = nuovo;
            return nuovo;
        }
    }
}

/// <summary>
/// Legge gli eventi scritti dal worker (outbox in <c>fitab.Evento</c>) e avvisa i
/// client che seguono i tornei coinvolti. Parte dall'ultimo evento esistente:
/// all'avvio non si rimanda la storia.
/// </summary>
public sealed class DistributoreEventi(
    IDbContextFactory<FitabDb> fabbrica,
    IHubContext<HubLiveFitab> hub,
    ILogger<DistributoreEventi> log) : BackgroundService
{
    private static readonly TimeSpan Cadenza = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        long ultimo = -1;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var db = await fabbrica.CreateDbContextAsync(ct);

                if (ultimo < 0)
                {
                    ultimo = await db.Eventi.MaxAsync(e => (long?)e.Id, ct) ?? 0;
                }
                else
                {
                    var nuovi = await db.Eventi.AsNoTracking()
                        .Where(e => e.Id > ultimo)
                        .OrderBy(e => e.Id).Take(500)
                        .Select(e => new { e.Id, e.Chiave })
                        .ToListAsync(ct);

                    if (nuovi.Count > 0)
                    {
                        ultimo = nuovi[^1].Id;
                        var tornei = nuovi.Select(e => Chiavi.TorneoLiveDi(e.Chiave))
                            .Where(t => t is not null).Distinct();

                        foreach (var torneo in tornei)
                            await hub.Clients.Group(HubLiveFitab.Gruppo(torneo!)).SendAsync(HubLive.Cambiato, torneo, ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Distribuzione eventi non riuscita");
            }

            try
            {
                await Task.Delay(Cadenza, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
