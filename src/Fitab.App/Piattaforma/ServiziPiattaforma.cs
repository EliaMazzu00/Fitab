using Fitab.Client;
using Fitab.UI.Servizi;

namespace Fitab.App.Piattaforma;

/// <summary>Archivio cifrato del sistema: Keystore su Android, Portachiavi su iOS.</summary>
public sealed class ArchivioSicuroMaui : IArchivioSicuro
{
    public async Task<string?> LeggiAsync(string chiave)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(chiave);
        }
        catch (Exception)
        {
            // SecureStorage non c'e' su Windows non pacchettizzato (solo sviluppo):
            // si ripiega sulle preferenze.
            return Preferences.Default.Get<string?>(chiave, null);
        }
    }

    public async Task ScriviAsync(string chiave, string valore)
    {
        try
        {
            await SecureStorage.Default.SetAsync(chiave, valore);
        }
        catch (Exception)
        {
            Preferences.Default.Set(chiave, valore);
        }
    }

    public Task RimuoviAsync(string chiave)
    {
        try
        {
            SecureStorage.Default.Remove(chiave);
        }
        catch (Exception)
        {
            // ignorata: si rimuove comunque dalle preferenze
        }

        Preferences.Default.Remove(chiave);
        return Task.CompletedTask;
    }
}

public sealed class PreferenzeMaui : IPreferenze
{
    public Task<string?> LeggiAsync(string chiave) =>
        Task.FromResult(Preferences.Default.Get<string?>(chiave, null));

    public Task ScriviAsync(string chiave, string valore)
    {
        Preferences.Default.Set(chiave, valore);
        return Task.CompletedTask;
    }
}

/// <summary>Il token di rinnovo sta nell'archivio cifrato del sistema.</summary>
public sealed class DepositoRinnovoMaui(IArchivioSicuro archivio) : IDepositoRinnovo
{
    private const string Chiave = "fitab.rinnovo";

    public Task<string?> LeggiAsync() => archivio.LeggiAsync(Chiave);

    public Task ScriviAsync(string? token) =>
        token is null ? archivio.RimuoviAsync(Chiave) : archivio.ScriviAsync(Chiave, token);
}

public sealed class AperturaEsternaMaui : AperturaEsterna
{
    public override Task ApriUrlAsync(string url) =>
        string.IsNullOrWhiteSpace(url) ? Task.CompletedTask : Prova(() => Launcher.Default.OpenAsync(url));

    public override Task ChiamaAsync(string numero)
    {
        var pulito = NumeroPulito(numero);
        if (pulito.Length == 0) return Task.CompletedTask;

        return Prova(() =>
        {
            PhoneDialer.Default.Open(pulito);
            return Task.FromResult(true);
        });
    }

    /// <summary>
    /// Lo schema dell'URL cambia per piattaforma: <c>geo:</c> esiste solo su Android,
    /// su iOS va usato maps.apple.com e su Windows lo schema bingmaps.
    /// </summary>
    public override Task CercaSuMappaAsync(string testo)
    {
        if (string.IsNullOrWhiteSpace(testo)) return Task.CompletedTask;

        var query = Uri.EscapeDataString(testo);
        var url = DeviceInfo.Current.Platform switch
        {
            var p when p == DevicePlatform.iOS || p == DevicePlatform.macOS => $"https://maps.apple.com/?q={query}",
            var p when p == DevicePlatform.WinUI => $"bingmaps:?q={query}",
            _ => $"geo:0,0?q={query}"
        };

        return ApriUrlAsync(url);
    }

    private static async Task Prova(Func<Task> azione)
    {
        try
        {
            await azione();
        }
        catch (Exception)
        {
            // Nessuna app in grado di gestire l'azione (o permesso negato).
        }
    }

    private static Task Prova(Func<Task<bool>> azione) => Prova(() => (Task)azione());
}
