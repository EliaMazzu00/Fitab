using Xunit;
using System.Net;
using Fitab.Server.Api.Sicurezza;
using Fitab.Server.Dati;
using Fitab.Server.Sync.Lavori;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Fitab.Tests;

public class ChiaviTest
{
    [Theory]
    [InlineData("news", "news")]
    [InlineData("calendario:storico", "calendario")]
    [InlineData("live:tornei", "live:tornei")]
    [InlineData("live:classifica:ABC-1:01-M:A", "live:classifica")]
    public void TipoEvento(string chiave, string atteso) => Assert.Equal(atteso, Chiavi.TipoEvento(chiave));

    [Theory]
    [InlineData("live:turni:ABC-1", "ABC-1")]
    [InlineData("live:classifica:ABC-1:01-M:", "ABC-1")]
    [InlineData("live:tornei", null)]
    [InlineData("news", null)]
    public void TorneoLiveDi(string chiave, string? atteso) => Assert.Equal(atteso, Chiavi.TorneoLiveDi(chiave));

    [Fact]
    public void InizioStoricoEPrimoGennaioDiDueAnniFa() =>
        Assert.Equal(new DateOnly(2024, 1, 1), Politiche.InizioStorico(new DateOnly(2026, 12, 2)));
}

public class AllegatiTest
{
    [Theory]
    [InlineData("202400011.pdf", true)]
    [InlineData("202400011Ris.pdf", true)]
    [InlineData("Locandina torneo (1).PDF", true)]
    [InlineData("../web.config", false)]
    [InlineData("..\\segreti.pdf", false)]
    [InlineData("a/b.pdf", false)]
    [InlineData("file.exe", false)]
    [InlineData(".pdf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void NomeValido(string? nome, bool valido) => Assert.Equal(valido, ArchivioAllegati.NomeValido(nome));

    [Theory]
    [InlineData("news", true)]
    [InlineData("locandine", true)]
    [InlineData("risultati", true)]
    [InlineData("..", false)]
    [InlineData("altro", false)]
    public void TipoValido(string tipo, bool valido) => Assert.Equal(valido, ArchivioAllegati.TipoValido(tipo));
}

public class TokenTest
{
    private static readonly OpzioniToken Opzioni = new()
    {
        Chiave = Convert.ToBase64String(new byte[48].Select((_, i) => (byte)(i * 7 + 3)).ToArray())
    };

    private static ServizioToken Servizio() => new(Options.Create(Opzioni), TimeProvider.System);

    [Fact]
    public async Task TokenEmessoESuperaLaValidazione()
    {
        var (token, scade) = Servizio().CreaAccesso(42, "AB123CD");
        Assert.True(scade > DateTimeOffset.UtcNow);

        var esito = await new JsonWebTokenHandler().ValidateTokenAsync(token, ServizioToken.Validazione(Opzioni));
        Assert.True(esito.IsValid);
        Assert.Equal("42", esito.Claims["sub"]);
        Assert.Equal("AB123CD", esito.Claims[Rivendicazioni.Tessera]);
    }

    [Fact]
    public async Task TokenFirmatoConAltraChiaveERifiutato()
    {
        var (token, _) = Servizio().CreaAccesso(1, "X");
        var altra = new OpzioniToken { Chiave = Convert.ToBase64String(new byte[32].Select(_ => (byte)9).ToArray()) };

        var esito = await new JsonWebTokenHandler().ValidateTokenAsync(token, ServizioToken.Validazione(altra));
        Assert.False(esito.IsValid);
    }

    [Fact]
    public void ChiaveCortaRifiutataAllAvvio() =>
        Assert.Throws<InvalidOperationException>(() =>
            new OpzioniToken { Chiave = Convert.ToBase64String(new byte[16]) }.ChiaveBytes());

    [Fact]
    public void TokenDiRinnovoCasualiEHashStabile()
    {
        var a = ServizioToken.NuovoTokenRinnovo();
        var b = ServizioToken.NuovoTokenRinnovo();
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 43);
        Assert.Equal(ServizioToken.Hash(a), ServizioToken.Hash(a));
        Assert.Equal(32, ServizioToken.Hash(a).Length);
    }
}

public class ReteTest
{
    [Theory]
    [InlineData("173.245.48.10", true)]
    [InlineData("::ffff:173.245.48.10", true)]
    [InlineData("2606:4700::1", true)]
    [InlineData("8.8.8.8", false)]
    public void RiconosceIProxyFidati(string ip, bool atteso)
    {
        var reti = Rete.Reti(["173.245.48.0/20", "2606:4700::/32"]);
        Assert.Equal(atteso, Rete.In(IPAddress.Parse(ip), reti));
    }

    // Tunnel: cloudflared chiama IIS da 127.0.0.1.
    [Theory]
    [InlineData("127.0.0.1", "93.40.1.2", true, "93.40.1.2")]       // dal Tunnel: vale l'IP del client
    [InlineData("127.0.0.1", "", false, "127.0.0.1")]              // chiamata locale vera
    [InlineData("127.0.0.1", "", true, "255.255.255.255")]         // da Cloudflare ma senza IP: mai locale
    [InlineData("8.8.8.8", "10.0.0.1", false, "8.8.8.8")]          // header falso da fuori: ignorato
    public void IpClientDietroIlTunnel(string remoto, string header, bool daCloudflare, string atteso)
    {
        var reti = Rete.Reti(["127.0.0.0/8", "::1/128", "173.245.48.0/20"]);
        Assert.Equal(IPAddress.Parse(atteso), Rete.IpClient(IPAddress.Parse(remoto), header, daCloudflare, reti));
    }
}

public class PianificazioneTest
{
    private static LavoroClassificaNazionale Lavoro() => new(
        null!, null!, TimeProvider.System,
        new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Sync:OraClassificaNazionale"] = "2" }).Build(),
        null!);

    private static DateTimeOffset Roma(int giorno, int ora, int minuto = 0) =>
        new(2026, 12, giorno, ora, minuto, 0, TimeSpan.FromHours(1));

    [Fact]
    public void SenzaStoriaParteSubito()
    {
        var ora = Roma(2, 10);
        Assert.Equal(ora, Lavoro().ProssimoAvvio(null, ora));
    }

    [Fact]
    public void FattaStanotteTornaDomaniAlleDue() =>
        Assert.Equal(Roma(3, 2), Lavoro().ProssimoAvvio(Roma(2, 2, 5), Roma(2, 10)));

    [Fact]
    public void FattaIeriAspettaLeDueDiOggi() =>
        Assert.Equal(Roma(2, 2), Lavoro().ProssimoAvvio(Roma(1, 2, 5), Roma(2, 1)));

    [Fact]
    public void TurnoSaltatoParteSubito() =>
        Assert.True(Lavoro().ProssimoAvvio(Roma(1, 2, 5), Roma(2, 10)) <= Roma(2, 10));
}

public class GironiTest
{
    // Struttura del regionale di Milazzo (29/11/2026): cinque turni tutti insieme
    // nel girone A, poi dal 6° il campo si divide in A, B e C.
    private static List<Fitab.Core.Models.LiveTurno> Milazzo(string? sonoQuiGirone = null)
    {
        var turni = new List<Fitab.Core.Models.LiveTurno>();
        for (var n = 1; n <= 7; n++)
        {
            var gironi = n <= 5 ? new[] { "A" } : new[] { "A", "B", "C" };
            foreach (var g in gironi)
                turni.Add(new Fitab.Core.Models.LiveTurno
                {
                    IdTurno = $"B00{n}{g}",
                    Codice = $"0{n}-D",
                    Descrizione = $"0{n}° Danese - girone {g}",
                    Girone = g,
                    Tipo = Fitab.Core.Models.TipoTurno.Danese,
                    SonoQui = g == sonoQuiGirone && n >= 6
                });
        }
        return turni;
    }

    [Fact]
    public void SenzaSceltaNonMescolaIGironi() =>
        Assert.Equal("A", Fitab.Core.Models.LiveTurnoExtensions.GironeDaMostrare(Milazzo(), ""));

    [Fact]
    public void SenzaSceltaMostraIlGironeDelTesserato() =>
        Assert.Equal("B", Fitab.Core.Models.LiveTurnoExtensions.GironeDaMostrare(Milazzo("B"), ""));

    [Fact]
    public void LaSceltaDellUtenteVince() =>
        Assert.Equal("C", Fitab.Core.Models.LiveTurnoExtensions.GironeDaMostrare(Milazzo("B"), "C"));

    [Fact]
    public void UnGironeInesistenteNonVieneUsato() =>
        Assert.Equal("A", Fitab.Core.Models.LiveTurnoExtensions.GironeDaMostrare(Milazzo(), "Z"));
}
