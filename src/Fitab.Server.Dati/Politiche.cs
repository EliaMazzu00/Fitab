namespace Fitab.Server.Dati;

/// <summary>Regole condivise fra worker e API, perche' devono dare lo stesso risultato.</summary>
public static class Politiche
{
    /// <summary>
    /// Fuso dei dati FITAB: le date dei tornei sono italiane, il server puo' non esserlo.
    /// </summary>
    public static readonly TimeZoneInfo FusoItalia = TrovaFuso();

    public static DateOnly OggiItalia(TimeProvider tempo) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(tempo.GetUtcNow(), FusoItalia).DateTime);

    public static DateTime OraItalia(TimeProvider tempo) =>
        TimeZoneInfo.ConvertTime(tempo.GetUtcNow(), FusoItalia).DateTime;

    /// <summary>
    /// Inizio del calendario storico tenuto aggiornato dal worker: il primo gennaio di
    /// due anni fa, lo stesso punto da cui partono le schermate dell'app.
    /// </summary>
    public static DateOnly InizioStorico(DateOnly oggi) => new(oggi.Year - 2, 1, 1);

    /// <summary>Classifiche tenute aggiornate: la generale (1) e quella dell'anno in corso.</summary>
    public static IReadOnlyList<int> TipiClassificaAttivi(DateOnly oggi) => [1, oggi.Year];

    /// <summary>Righe per pagina restituite da FITAB.</summary>
    public const int VociPerPagina = 50;

    private static TimeZoneInfo TrovaFuso()
    {
        foreach (var id in new[] { "Europe/Rome", "W. Europe Standard Time" })
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var fuso)) return fuso;
        }

        return TimeZoneInfo.Local;
    }
}
