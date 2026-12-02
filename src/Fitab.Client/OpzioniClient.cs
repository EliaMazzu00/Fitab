using System.Text.Json;

namespace Fitab.Client;

public sealed class OpzioniClient
{
    /// <summary>Indirizzo della nostra API, es. https://fitab.api.mazzuchelli.it/.</summary>
    public Uri BaseApi { get; set; } = new("https://fitab.api.mazzuchelli.it/");

    /// <summary>
    /// "app" o "web": sul web il token di rinnovo vive in un cookie HttpOnly che il
    /// codice non vede, nell'app sta nell'archivio cifrato del sistema.
    /// </summary>
    public string Dispositivo { get; set; } = Contracts.TipoDispositivo.App;

    /// <summary>
    /// Ritocco delle richieste di autenticazione. Il WebAssembly lo usa per dire al
    /// browser di includere il cookie (<c>credentials: include</c>).
    /// </summary>
    public Action<HttpRequestMessage>? PreparaRichiestaAuth { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>Dove conservare il token di rinnovo fra un avvio e l'altro.</summary>
public interface IDepositoRinnovo
{
    Task<string?> LeggiAsync();
    Task ScriviAsync(string? token);
}

/// <summary>Sul web non si conserva niente: il token e' nel cookie, gestito dal browser.</summary>
public sealed class DepositoRinnovoCookie : IDepositoRinnovo
{
    public Task<string?> LeggiAsync() => Task.FromResult<string?>(null);
    public Task ScriviAsync(string? token) => Task.CompletedTask;
}

/// <summary>Il server chiede il consenso alla conservazione del codice fiscale.</summary>
public sealed class ConsensoRichiestoException()
    : Exception("Serve il consenso alla conservazione del codice fiscale.");

/// <summary>La sessione non e' piu' valida: serve un nuovo accesso.</summary>
public sealed class SessioneScadutaException() : Exception("Sessione scaduta.");
