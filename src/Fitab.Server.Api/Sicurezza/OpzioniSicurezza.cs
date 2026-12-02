namespace Fitab.Server.Api.Sicurezza;

/// <summary>Configurazione dei token. La chiave non sta mai in appsettings.json.</summary>
public sealed class OpzioniToken
{
    /// <summary>Chiave HMAC in Base64, almeno 32 byte (variabile Token__Chiave).</summary>
    public string Chiave { get; set; } = "";

    public string Emittente { get; set; } = "https://fitab.api.mazzuchelli.it";
    public string Destinatario { get; set; } = "fitab";

    public TimeSpan DurataAccesso { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan DurataRinnovo { get; set; } = TimeSpan.FromDays(60);

    public byte[] ChiaveBytes()
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(Chiave);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("Token:Chiave non e' Base64 valido.");
        }

        if (bytes.Length < 32)
            throw new InvalidOperationException("Token:Chiave deve essere di almeno 32 byte.");

        return bytes;
    }
}

/// <summary>Origini web ammesse e cookie del token di rinnovo.</summary>
public sealed class OpzioniWeb
{
    /// <summary>Origini CORS ammesse, es. https://fitab.mazzuchelli.it.</summary>
    public string[] Origini { get; set; } = ["https://fitab.mazzuchelli.it"];

    public const string NomeCookie = "__Secure-fitab-rinnovo";
}

/// <summary>Soglie per il blocco temporaneo degli accessi.</summary>
public sealed class OpzioniAccesso
{
    public int TentativiPerTessera { get; set; } = 5;
    public int TentativiPerOrigine { get; set; } = 20;
    public TimeSpan Finestra { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Sale per l'hash degli IP: senza, un hash di un IPv4 si inverte in un attimo.</summary>
    public string SaleOrigine { get; set; } = "";
}
