namespace Fitab.Server.Sync.Lavori;

/// <summary>
/// Un lavoro periodico del worker. Il pianificatore lo esegue quando e' il momento,
/// registra esito e durata in <c>fitab.StatoLavoro</c> e, dopo un errore, lo riprova
/// con attesa crescente invece di insistere a vuoto.
/// </summary>
public abstract class Lavoro
{
    public abstract string Nome { get; }

    /// <summary>Distanza fra due esecuzioni riuscite.</summary>
    public abstract TimeSpan Intervallo { get; }

    /// <summary>
    /// Prossima esecuzione dopo un successo. Di norma ultimo successo + intervallo;
    /// i lavori notturni la spostano all'ora giusta.
    /// </summary>
    public virtual DateTimeOffset ProssimoAvvio(DateTimeOffset? ultimoSuccesso, DateTimeOffset ora) =>
        ultimoSuccesso is null ? ora : ultimoSuccesso.Value + Intervallo;

    public abstract Task EseguiAsync(CancellationToken ct);
}
