namespace Fitab.Server.Dati.Entita;

// ---------------------------------------------------------------------------
// Schema "fitab": copia dei dati FITAB. La scrive il worker (e l'API quando
// legge "di passaggio" qualcosa che non c'e' ancora).
// ---------------------------------------------------------------------------

/// <summary>
/// Una risposta di FITAB, gia' convertita nel modello di dominio e salvata in JSON.
/// <para>
/// La chiave ha la stessa forma della richiesta del client (vedi <see cref="Chiavi"/>):
/// l'API risponde leggendo una riga, senza ricomporre nulla. L'hash serve a capire
/// se un aggiornamento ha cambiato davvero qualcosa, e quindi se generare un evento.
/// </para>
/// </summary>
public sealed class Documento
{
    public required string Chiave { get; set; }
    public required string Json { get; set; }
    public required byte[] Hash { get; set; }

    /// <summary>Ultima volta che il contenuto e' cambiato.</summary>
    public DateTimeOffset AggiornatoIl { get; set; }

    /// <summary>Ultima volta che FITAB e' stata interrogata con successo per questa chiave.</summary>
    public DateTimeOffset VerificatoIl { get; set; }

    public string? UltimoErrore { get; set; }
    public DateTimeOffset? ErroreIl { get; set; }
}

/// <summary>
/// Una riga della classifica nazionale completa. Serve a cio' che la paginazione di
/// FITAB non permette: trovare un tesserato, cercare per nome, tenere lo storico.
/// </summary>
public sealed class VoceClassificaDb
{
    public long Id { get; set; }
    public int Tipo { get; set; }
    public int Posizione { get; set; }
    public required string Tessera { get; set; }
    public required string CognomeNome { get; set; }
    public int Punti { get; set; }
    public int IdCircolo { get; set; }
    public string Circolo { get; set; } = "";
    public string Regione { get; set; } = "";
    public string Provincia { get; set; } = "";
    public int Categoria { get; set; }
    public DateTimeOffset AggiornataIl { get; set; }
}

/// <summary>Fotografia giornaliera della posizione: base per variazioni e notifiche.</summary>
public sealed class StoricoClassifica
{
    public int Tipo { get; set; }
    public required string Tessera { get; set; }
    public DateOnly Data { get; set; }
    public int Posizione { get; set; }
    public int Punti { get; set; }
}

/// <summary>
/// Ogni torneo live mai visto. FITAB tiene l'elenco solo per una settimana: qui
/// restano per sempre, e con loro i documenti di turni e classifiche.
/// </summary>
public sealed class LiveArchivio
{
    public required string Codice { get; set; }
    public DateOnly? Data { get; set; }
    public int IdCircolo { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset PrimaVista { get; set; }
    public DateTimeOffset UltimaVista { get; set; }
}

/// <summary>PDF scaricato da FITAB e servito dalla nostra API.</summary>
public sealed class Allegato
{
    public required string Tipo { get; set; }
    public required string NomeFile { get; set; }
    public long Dimensione { get; set; }
    public byte[]? Hash { get; set; }
    public DateTimeOffset ScaricatoIl { get; set; }
}

/// <summary>
/// Outbox dei cambiamenti. Il worker scrive, l'API legge per avvisare i client via
/// SignalR; in fase 2 lo leggera' anche il servizio delle notifiche.
/// </summary>
public sealed class Evento
{
    public long Id { get; set; }
    public required string Tipo { get; set; }
    public required string Chiave { get; set; }
    public DateTimeOffset CreatoIl { get; set; }
}

/// <summary>Stato di un lavoro del worker: monitoraggio e ETag.</summary>
public sealed class StatoLavoroDb
{
    public required string Nome { get; set; }
    public DateTimeOffset? UltimoAvvio { get; set; }
    public DateTimeOffset? UltimoSuccesso { get; set; }
    public string? UltimoErrore { get; set; }
    public DateTimeOffset? ErroreIl { get; set; }
    public int DurataMs { get; set; }
}

// ---------------------------------------------------------------------------
// Schema "app": utenti. Li scrive l'API; il worker legge solo cio' che gli serve.
// ---------------------------------------------------------------------------

public sealed class Utente
{
    public int Id { get; set; }
    public required string Tessera { get; set; }
    public string Nominativo { get; set; } = "";
    public string Tipo { get; set; } = "";
    public int IdCircolo { get; set; }
    public string Associazione { get; set; } = "";
    public string DataValidita { get; set; } = "";

    /// <summary>Cifrato con Data Protection. Null se non c'e' consenso.</summary>
    public string? CodiceFiscaleCifrato { get; set; }

    public int? ConsensoVersione { get; set; }
    public DateTimeOffset? ConsensoIl { get; set; }

    public DateTimeOffset CreatoIl { get; set; }
    public DateTimeOffset UltimoAccesso { get; set; }

    public List<Sessione> Sessioni { get; set; } = [];
}

/// <summary>
/// Una sessione = un token di rinnovo. Il token non e' salvato: solo il suo hash.
/// Ruota a ogni uso; tutte le rotazioni della stessa sessione condividono la
/// <see cref="Famiglia"/>, che viene revocata per intero se un token gia' usato
/// ricompare (furto).
/// </summary>
public sealed class Sessione
{
    public Guid Id { get; set; }
    public int UtenteId { get; set; }
    public Utente? Utente { get; set; }
    public Guid Famiglia { get; set; }
    public required byte[] HashToken { get; set; }
    public required string Dispositivo { get; set; }
    public DateTimeOffset CreataIl { get; set; }
    public DateTimeOffset ScadeIl { get; set; }
    public DateTimeOffset? UsataIl { get; set; }
    public DateTimeOffset? RevocataIl { get; set; }
}

/// <summary>Dati personali scaricati da FITAB con il codice fiscale (posizione, punteggi).</summary>
public sealed class DatoPersonale
{
    public int UtenteId { get; set; }
    public required string Chiave { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset AggiornatoIl { get; set; }
}

/// <summary>Tentativi di accesso, per il blocco temporaneo.</summary>
public sealed class TentativoAccesso
{
    public long Id { get; set; }
    public required string Tessera { get; set; }

    /// <summary>Hash dell'IP (con sale): basta per contare, non identifica nessuno.</summary>
    public required string Origine { get; set; }

    public DateTimeOffset Momento { get; set; }
    public bool Riuscito { get; set; }
}
