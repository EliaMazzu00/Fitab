namespace Fitab.Contracts;

/// <summary>Percorsi della nostra API, condivisi fra server e client.</summary>
public static class Percorsi
{
    public const string Base = "/api/v1";
    public const string HubLive = "/hub/live";

    /// <summary>Tipi di allegato serviti da <c>/allegati/{tipo}/{nome}</c>.</summary>
    public static class Allegati
    {
        public const string News = "news";
        public const string Locandina = "locandine";
        public const string Risultati = "risultati";

        public static readonly IReadOnlyList<string> Tutti = [News, Locandina, Risultati];
    }

    /// <summary>Codici dei problemi restituiti in <c>ProblemDetails.Type</c>.</summary>
    public static class Problemi
    {
        public const string ConsensoRichiesto = "urn:fitab:consenso-richiesto";
        public const string CredenzialiNonValide = "urn:fitab:credenziali-non-valide";
        public const string TroppiTentativi = "urn:fitab:troppi-tentativi";
        public const string FonteNonDisponibile = "urn:fitab:fonte-non-disponibile";
    }
}

/// <summary>Metodi del hub SignalR del live.</summary>
public static class HubLive
{
    /// <summary>Client → server: segui un torneo.</summary>
    public const string Segui = "Segui";

    /// <summary>Client → server: smetti di seguirlo.</summary>
    public const string Lascia = "Lascia";

    /// <summary>Server → client: qualcosa del torneo e' cambiato (argomento: id torneo).</summary>
    public const string Cambiato = "Cambiato";
}

public sealed record StatoServer
{
    public required DateTimeOffset Ora { get; init; }
    public required IReadOnlyList<StatoLavoro> Lavori { get; init; }
}

public sealed record StatoLavoro
{
    public required string Nome { get; init; }
    public DateTimeOffset? UltimoSuccesso { get; init; }
    public bool InErrore { get; init; }
}
