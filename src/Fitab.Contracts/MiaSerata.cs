using Fitab.Core.Models;

namespace Fitab.Contracts;

/// <summary>
/// Torneo live di oggi in cui gioca il tesserato autenticato: la home lo mette in
/// cima a tutto. Risposta di <c>GET /me/live</c> (204 se oggi non gioca).
/// </summary>
public sealed record MiaSerata
{
    public required LiveTorneo Torneo { get; init; }

    /// <summary>Girone in cui gioca; vuoto se il torneo non si divide in gironi.</summary>
    public string Girone { get; init; } = "";

    /// <summary>Codice dell'ultimo turno in cui compare, es. "04-D". "0-P" se ha solo il posto al tavolo.</summary>
    public string Turno { get; init; } = "";

    /// <summary>Descrizione del turno, es. "04° Danese".</summary>
    public string DescrizioneTurno { get; init; } = "";

    /// <summary>Posizione nel turno, gia' formattata da FITAB (es. "3°"). Vuota se non ancora giocato.</summary>
    public string Posizione { get; init; } = "";

    /// <summary>Tavolo nel turno indicato.</summary>
    public int? Tavolo { get; init; }

    /// <summary>La coppia come la scrive FITAB, es. "ROSSI MARIO - BIANCHI ANNA".</summary>
    public string Coppia { get; init; } = "";

    public int VP { get; init; }

    /// <summary>Vero se ha solo l'abbinamento ai tavoli e nessun turno con risultati.</summary>
    public bool SoloAbbinamento => Turno == "0-P";
}
