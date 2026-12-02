using System.Text.Json;
using Fitab.Data.Cache;
using Fitab.UI.Servizi;
using Microsoft.JSInterop;

namespace Fitab.Web;

/// <summary>
/// localStorage del browser. Ci finiscono solo dati non segreti: il profilo mostrato
/// all'avvio (nome, tessera, circolo) e le preferenze. Mai token, mai codice fiscale.
/// </summary>
public sealed class ArchivioLocalStorage(IJSRuntime js) : IArchivioSicuro
{
    public async Task<string?> LeggiAsync(string chiave)
    {
        try
        {
            return await js.InvokeAsync<string?>("localStorage.getItem", chiave);
        }
        catch (JSException)
        {
            return null; // navigazione privata o archivio disattivato
        }
    }

    public async Task ScriviAsync(string chiave, string valore)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", chiave, valore);
        }
        catch (JSException)
        {
            // archivio pieno o disattivato: l'app funziona lo stesso
        }
    }

    public async Task RimuoviAsync(string chiave)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.removeItem", chiave);
        }
        catch (JSException)
        {
            // ignorata
        }
    }
}

public sealed class PreferenzeLocalStorage(IJSRuntime js) : IPreferenze
{
    private readonly ArchivioLocalStorage _archivio = new(js);

    public Task<string?> LeggiAsync(string chiave) => _archivio.LeggiAsync(chiave);
    public Task ScriviAsync(string chiave, string valore) => _archivio.ScriviAsync(chiave, valore);
}

/// <summary>
/// Cache dei dati nel localStorage, cosi' anche sul web la pagina si disegna subito
/// con l'ultimo dato visto. Il localStorage ha pochi MB: se si riempie si svuota la
/// nostra parte e si ricomincia, perche' e' solo una cache.
/// </summary>
public sealed class CacheLocalStorage(IJSRuntime js) : ICacheStore
{
    private const string Prefisso = "fitab.cache.";

    private sealed record Voce<T>(T Valore, DateTimeOffset AggiornatoIl);

    public async Task<Cached<T>?> LeggiAsync<T>(string chiave, CancellationToken ct = default)
    {
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", ct, Prefisso + chiave);
            if (string.IsNullOrEmpty(json)) return null;

            var voce = JsonSerializer.Deserialize<Voce<T>>(json, Fitab.Client.OpzioniClient.Json);
            return voce is null ? null : new Cached<T>(voce.Valore, voce.AggiornatoIl, DaCache: true);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task ScriviAsync<T>(string chiave, T valore, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(new Voce<T>(valore, DateTimeOffset.Now), Fitab.Client.OpzioniClient.Json);
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", ct, Prefisso + chiave, json);
        }
        catch (JSException)
        {
            // Quota superata: si fa spazio togliendo la sola cache e si riprova una volta.
            try
            {
                await js.InvokeVoidAsync("fitab.svuotaArchivio", ct, Prefisso);
                await js.InvokeVoidAsync("localStorage.setItem", ct, Prefisso + chiave, json);
            }
            catch (JSException)
            {
                // Pazienza: la cache e' un'ottimizzazione.
            }
        }
    }
}

public sealed class AperturaEsternaWeb(IJSRuntime js) : AperturaEsterna
{
    public override async Task ApriUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        await js.InvokeVoidAsync("fitab.apri", url);
    }

    public override Task ChiamaAsync(string numero)
    {
        var pulito = NumeroPulito(numero);
        return pulito.Length == 0 ? Task.CompletedTask : ApriUrlAsync($"tel:{pulito}");
    }

    public override Task CercaSuMappaAsync(string testo) =>
        string.IsNullOrWhiteSpace(testo)
            ? Task.CompletedTask
            : ApriUrlAsync($"https://www.google.com/maps/search/?api=1&query={Uri.EscapeDataString(testo)}");
}
