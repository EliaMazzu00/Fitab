namespace Fitab.Contracts;

/// <summary>Versione dell'informativa sul trattamento del codice fiscale.</summary>
/// <remarks>
/// Si incrementa quando cambia il testo dell'informativa: chi aveva dato il
/// consenso a una versione precedente deve darlo di nuovo.
/// </remarks>
public static class Consenso
{
    public const int VersioneCorrente = 1;
}

/// <summary>Da dove arriva la richiesta: cambia dove vive il token di rinnovo.</summary>
public static class TipoDispositivo
{
    /// <summary>App MAUI: il token di rinnovo torna nel corpo e va in SecureStorage.</summary>
    public const string App = "app";

    /// <summary>Browser: il token di rinnovo va in un cookie HttpOnly, mai nel corpo.</summary>
    public const string Web = "web";
}

public sealed record RichiestaAccesso
{
    public required string Tessera { get; init; }
    public required string CodiceFiscale { get; init; }

    /// <summary>
    /// Vero se l'utente accetta che il server conservi il codice fiscale (cifrato)
    /// per scaricare punteggi e posizione personale anche quando l'app e' chiusa.
    /// </summary>
    public bool Consenso { get; init; }

    public string Dispositivo { get; init; } = TipoDispositivo.App;
}

public sealed record RichiestaRinnovo
{
    /// <summary>Solo per l'app: sul web il token arriva nel cookie.</summary>
    public string? TokenRinnovo { get; init; }
}

public sealed record RichiestaConsenso
{
    /// <summary>Il codice fiscale va reinserito: il server non lo conosce senza consenso.</summary>
    public required string CodiceFiscale { get; init; }
}

public sealed record ProfiloUtente
{
    public required string Tessera { get; init; }
    public string Nominativo { get; init; } = "";
    public string Tipo { get; init; } = "";
    public int IdCircolo { get; init; }
    public string Associazione { get; init; } = "";
    public string DataValidita { get; init; } = "";

    /// <summary>Vero se il consenso e' stato dato alla versione corrente dell'informativa.</summary>
    public bool Consenso { get; init; }
}

public sealed record RispostaSessione
{
    /// <summary>JWT di breve durata, da tenere solo in memoria.</summary>
    public required string TokenAccesso { get; init; }

    public required DateTimeOffset ScadeIl { get; init; }

    /// <summary>Valorizzato solo per l'app. Sul web e' null: il token sta nel cookie.</summary>
    public string? TokenRinnovo { get; init; }

    public required ProfiloUtente Profilo { get; init; }
}
