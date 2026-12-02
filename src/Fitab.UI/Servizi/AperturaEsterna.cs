namespace Fitab.UI.Servizi;

/// <summary>
/// Azioni che escono dall'app: PDF, telefono, email, mappe, sito.
/// <para>
/// Ogni host la implementa a modo suo: l'app MAUI con i launcher del sistema, il web
/// aprendo una nuova scheda o un link <c>tel:</c>/<c>mailto:</c>. I PDF si aprono
/// nel visualizzatore di sistema: sono impaginati per la stampa, dentro una WebView
/// a 375px diventano illeggibili.
/// </para>
/// </summary>
public abstract class AperturaEsterna
{
    public abstract Task ApriUrlAsync(string url);

    public abstract Task ChiamaAsync(string numero);

    public Task ScriviEmailAsync(string indirizzo, string? oggetto = null)
    {
        if (string.IsNullOrWhiteSpace(indirizzo)) return Task.CompletedTask;

        var url = $"mailto:{indirizzo}";
        if (!string.IsNullOrWhiteSpace(oggetto))
            url += $"?subject={Uri.EscapeDataString(oggetto)}";

        return ApriUrlAsync(url);
    }

    /// <summary>
    /// Ricerca su mappa per testo libero: gli indirizzi dei circoli arrivano dal CMS in
    /// forma libera, e un placemark costruito a pezzi non li ritrova.
    /// </summary>
    public abstract Task CercaSuMappaAsync(string testo);

    /// <summary>Solo cifre e "+": il resto (spazi, trattini, testo) non si compone.</summary>
    protected static string NumeroPulito(string numero) =>
        new(numero.Where(c => char.IsDigit(c) || c == '+').ToArray());
}
