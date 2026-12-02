using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Fitab.Contracts;
using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fitab.Server.Dati;

/// <summary>
/// PDF di FITAB (allegati delle news, locandine, classifiche finali) conservati su
/// disco e serviti dalla nostra API, cosi' il client non contatta mai FITAB.
/// <para>
/// Sicurezza: il nome del file deve rispettare uno schema stretto (niente percorsi,
/// niente "..") e l'URL di origine e' sempre una delle cartelle fisse di FITAB, mai
/// un indirizzo scelto da chi fa la richiesta. Si accettano solo PDF veri, fino a 25 MB.
/// </para>
/// </summary>
public sealed partial class ArchivioAllegati(
    IDbContextFactory<FitabDb> fabbrica,
    IHttpClientFactory http,
    FonteFitab fonte,
    IConfiguration config,
    TimeProvider tempo,
    ILogger<ArchivioAllegati> log)
{
    public const string ClientHttp = "fitab-allegati";
    private const long DimensioneMassima = 25 * 1024 * 1024;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _lucchetti = new();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._()\-]{0,140}\.pdf$", RegexOptions.IgnoreCase)]
    private static partial Regex SchemaNome();

    public static bool NomeValido(string? nome) =>
        !string.IsNullOrEmpty(nome) && !nome.Contains("..") && SchemaNome().IsMatch(nome);

    public static bool TipoValido(string? tipo) =>
        tipo is not null && Percorsi.Allegati.Tutti.Contains(tipo);

    private string Cartella => Path.GetFullPath(
        string.IsNullOrWhiteSpace(config["Allegati:Cartella"])
            ? Path.Combine(AppContext.BaseDirectory, "allegati")
            : config["Allegati:Cartella"]!);

    /// <summary>Percorso su disco, verificato che resti dentro la cartella degli allegati.</summary>
    private string Percorso(string tipo, string nome)
    {
        var radice = Cartella;
        var completo = Path.GetFullPath(Path.Combine(radice, tipo, nome));
        if (!completo.StartsWith(radice + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Percorso non valido.");
        return completo;
    }

    /// <summary>
    /// Percorso locale del PDF, scaricandolo se non c'e' ancora. Null se il file non
    /// esiste su FITAB o il nome non e' valido.
    /// </summary>
    public async Task<string?> OttieniAsync(string tipo, string nome, CancellationToken ct)
    {
        if (!TipoValido(tipo) || !NomeValido(nome)) return null;

        var percorso = Percorso(tipo, nome);
        if (File.Exists(percorso)) return percorso;

        var lucchetto = _lucchetti.GetOrAdd(percorso, _ => new SemaphoreSlim(1, 1));
        await lucchetto.WaitAsync(ct);
        try
        {
            if (File.Exists(percorso)) return percorso;
            return await ScaricaAsync(tipo, nome, percorso, ct) ? percorso : null;
        }
        finally
        {
            lucchetto.Release();
        }
    }

    private string UrlOrigine(string tipo, string nome) => tipo switch
    {
        Percorsi.Allegati.News => fonte.Api.UrlAllegatoNews(nome),
        Percorsi.Allegati.Locandina => fonte.Api.UrlLocandinaTorneo(nome),
        Percorsi.Allegati.Risultati => fonte.Api.UrlRisultatiTorneo(nome),
        _ => throw new ArgumentOutOfRangeException(nameof(tipo))
    };

    private async Task<bool> ScaricaAsync(string tipo, string nome, string percorso, CancellationToken ct)
    {
        var client = http.CreateClient(ClientHttp);
        using var risposta = await client.GetAsync(UrlOrigine(tipo, nome), HttpCompletionOption.ResponseHeadersRead, ct);

        if (!risposta.IsSuccessStatusCode)
        {
            log.LogInformation("Allegato {Tipo}/{Nome}: FITAB risponde {Stato}", tipo, nome, (int)risposta.StatusCode);
            return false;
        }

        if (risposta.Content.Headers.ContentLength > DimensioneMassima) return false;

        Directory.CreateDirectory(Path.GetDirectoryName(percorso)!);
        var temporaneo = percorso + ".tmp";

        long dimensione;
        byte[] hash;
        await using (var origine = await risposta.Content.ReadAsStreamAsync(ct))
        await using (var destinazione = File.Create(temporaneo))
        {
            var buffer = new byte[81920];
            var intestazione = new byte[4];
            var letti = 0;
            dimensione = 0;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            int n;
            while ((n = await origine.ReadAsync(buffer, ct)) > 0)
            {
                if (letti < 4)
                {
                    var copia = Math.Min(4 - letti, n);
                    Array.Copy(buffer, 0, intestazione, letti, copia);
                    letti += copia;
                }

                dimensione += n;
                if (dimensione > DimensioneMassima) break;

                sha.AppendData(buffer, 0, n);
                await destinazione.WriteAsync(buffer.AsMemory(0, n), ct);
            }

            hash = sha.GetHashAndReset();

            // Solo PDF veri: "%PDF" in testa al file.
            if (dimensione > DimensioneMassima || letti < 4 ||
                intestazione is not [0x25, 0x50, 0x44, 0x46])
            {
                dimensione = -1;
            }
        }

        if (dimensione < 0)
        {
            File.Delete(temporaneo);
            log.LogWarning("Allegato {Tipo}/{Nome} scartato: non e' un PDF o e' troppo grande", tipo, nome);
            return false;
        }

        File.Move(temporaneo, percorso, overwrite: true);

        await using var db = await fabbrica.CreateDbContextAsync(ct);
        var esistente = await db.Allegati.FindAsync([tipo, nome], ct);
        if (esistente is null)
        {
            db.Allegati.Add(new Allegato
            {
                Tipo = tipo, NomeFile = nome, Dimensione = dimensione,
                Hash = hash, ScaricatoIl = tempo.GetUtcNow()
            });
        }
        else
        {
            esistente.Dimensione = dimensione;
            esistente.Hash = hash;
            esistente.ScaricatoIl = tempo.GetUtcNow();
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Inserito in parallelo dall'altro processo: il file e' comunque su disco.
        }

        return true;
    }
}
