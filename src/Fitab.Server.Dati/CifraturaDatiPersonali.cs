using Microsoft.AspNetCore.DataProtection;

namespace Fitab.Server.Dati;

/// <summary>
/// Cifra il codice fiscale prima che arrivi al database.
/// <para>
/// AES-256-CBC + HMAC-SHA256 (Data Protection). Chi ha accesso al database o ai
/// backup senza le chiavi vede solo testo cifrato. Lo "scopo" fa parte della chiave
/// derivata: un valore cifrato per il codice fiscale non si decifra con nessun altro
/// protettore dell'applicazione.
/// </para>
/// </summary>
public sealed class CifraturaDatiPersonali(IDataProtectionProvider provider)
{
    private readonly IDataProtector _cf = provider.CreateProtector("Fitab.CodiceFiscale.v1");

    public string CifraCodiceFiscale(string codiceFiscale) =>
        _cf.Protect(codiceFiscale.Trim().ToUpperInvariant());

    public string DecifraCodiceFiscale(string cifrato) => _cf.Unprotect(cifrato);
}
