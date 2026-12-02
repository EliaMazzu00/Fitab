using Microsoft.IdentityModel.JsonWebTokens;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Fitab.Server.Api.Sicurezza;

public static class Rivendicazioni
{
    public const string Tessera = "tessera";
}

/// <summary>Emissione dei token d'accesso (JWT) e dei token di rinnovo (casuali).</summary>
public sealed class ServizioToken(IOptions<OpzioniToken> opzioni, TimeProvider tempo)
{
    private readonly OpzioniToken _o = opzioni.Value;

    public (string Token, DateTimeOffset ScadeIl) CreaAccesso(int utenteId, string tessera)
    {
        var ora = tempo.GetUtcNow();
        var scade = ora + _o.DurataAccesso;

        var descrittore = new SecurityTokenDescriptor
        {
            Issuer = _o.Emittente,
            Audience = _o.Destinatario,
            IssuedAt = ora.UtcDateTime,
            NotBefore = ora.UtcDateTime,
            Expires = scade.UtcDateTime,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, utenteId.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
                new Claim(Rivendicazioni.Tessera, tessera)
            ]),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(_o.ChiaveBytes()), SecurityAlgorithms.HmacSha256)
        };

        var gestore = new JsonWebTokenHandler();
        return (gestore.CreateToken(descrittore), scade);
    }

    public static TokenValidationParameters Validazione(OpzioniToken o) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = o.Emittente,
        ValidateAudience = true,
        ValidAudience = o.Destinatario,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(o.ChiaveBytes()),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        NameClaimType = JwtRegisteredClaimNames.Sub
    };

    /// <summary>256 bit casuali, codificati Base64URL.</summary>
    public static string NuovoTokenRinnovo() =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    /// <summary>In database finisce solo questo: chi legge la tabella non puo' usare i token.</summary>
    public static byte[] Hash(string tokenRinnovo) =>
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tokenRinnovo));
}
