using Fitab.Core.Models;

namespace Fitab.Server.Dati;

/// <summary>
/// Chiavi dei documenti. Hanno la forma della richiesta che li produce: cosi' l'API
/// trova la risposta con una sola lettura e il worker sa cosa tenere aggiornato.
/// Il primo segmento e' il tipo dell'evento generato quando il documento cambia.
/// </summary>
public static class Chiavi
{
    public const string News = "news";
    public static string NewsDettaglio(ContenutoId id) => $"news:{id.Anno}:{id.Progressivo}";

    /// <summary>Calendario da oggi in avanti (FITAB senza DaData).</summary>
    public const string Calendario = "calendario";

    /// <summary>Calendario dall'inizio dello storico che teniamo aggiornato.</summary>
    public const string CalendarioStorico = "calendario:storico";

    /// <summary>Calendario da una data piu' vecchia dello storico: letto solo su richiesta.</summary>
    public static string CalendarioDa(DateOnly da) => $"calendario:da:{da:yyyyMMdd}";

    public static string Torneo(ContenutoId id) => $"torneo:{id.Anno}:{id.Progressivo}";

    public const string Circoli = "circoli";
    public static string Circolo(int codice) => $"circolo:{codice}";

    public static string Arbitri(int anno) => $"arbitri:{anno}";

    public static string Classifica(int tipo, int? circolo, int daPosizione) =>
        $"classifica:{tipo}:{circolo?.ToString() ?? "all"}:{daPosizione}";

    public const string LiveTornei = "live:tornei";
    public static string LiveTurni(string idTorneo) => $"live:turni:{idTorneo}";

    public static string LiveClassifica(string idTorneo, string turno, string girone) =>
        $"live:classifica:{idTorneo}:{turno}:{girone}";

    /// <summary>Tipo dell'evento associato a una chiave: "news", "live:classifica", ...</summary>
    public static string TipoEvento(string chiave)
    {
        var parti = chiave.Split(':');
        return parti[0] == "live" && parti.Length > 1 ? $"live:{parti[1]}" : parti[0];
    }

    /// <summary>Id del torneo live a cui si riferisce una chiave, o null.</summary>
    public static string? TorneoLiveDi(string chiave)
    {
        var parti = chiave.Split(':');
        return parti.Length >= 3 && parti[0] == "live" && parti[1] is "turni" or "classifica"
            ? parti[2]
            : null;
    }
}
