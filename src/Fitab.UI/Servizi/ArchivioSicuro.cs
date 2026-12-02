namespace Fitab.UI.Servizi;

/// <summary>
/// Archivio locale protetto: nell'app e' quello del sistema (Keystore su Android,
/// Portachiavi su iOS), sul web e' il localStorage, dove finiscono solo dati non
/// segreti (il profilo mostrato all'avvio). I token sul web non passano mai di qui.
/// </summary>
public interface IArchivioSicuro
{
    Task<string?> LeggiAsync(string chiave);
    Task ScriviAsync(string chiave, string valore);
    Task RimuoviAsync(string chiave);
}

/// <summary>Preferenze dell'interfaccia (tema, filtri): nessun dato personale.</summary>
public interface IPreferenze
{
    Task<string?> LeggiAsync(string chiave);
    Task ScriviAsync(string chiave, string valore);
}
