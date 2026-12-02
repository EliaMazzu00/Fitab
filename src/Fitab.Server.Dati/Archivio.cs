using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fitab.Server.Dati.Entita;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Dati;

/// <summary>Un documento deserializzato, con le sue date.</summary>
public sealed record Dato<T>(T Valore, DateTimeOffset AggiornatoIl, DateTimeOffset VerificatoIl);

/// <summary>
/// Archivio dei documenti FITAB su SQL Server.
/// <para>
/// Scrive solo se il contenuto e' cambiato (confronto per hash) e, quando cambia,
/// accoda un <see cref="Evento"/> nella stessa transazione: chi legge gli eventi
/// trova sempre il documento gia' aggiornato.
/// </para>
/// </summary>
public sealed class Archivio(IDbContextFactory<FitabDb> fabbrica, TimeProvider tempo)
{
    /// <summary>Serializzazione condivisa da worker, API e client.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Documento?> LeggiGrezzoAsync(string chiave, CancellationToken ct = default)
    {
        await using var db = await fabbrica.CreateDbContextAsync(ct);
        return await db.Documenti.AsNoTracking().FirstOrDefaultAsync(d => d.Chiave == chiave, ct);
    }

    public async Task<Dato<T>?> LeggiAsync<T>(string chiave, CancellationToken ct = default)
    {
        var doc = await LeggiGrezzoAsync(chiave, ct);
        return doc is null ? null : Deserializza<T>(doc);
    }

    public static Dato<T> Deserializza<T>(Documento doc) =>
        new(JsonSerializer.Deserialize<T>(doc.Json, Json)!, doc.AggiornatoIl, doc.VerificatoIl);

    /// <summary>Salva il valore. Restituisce vero se il contenuto e' cambiato.</summary>
    public async Task<bool> ScriviAsync<T>(string chiave, T valore, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(valore, Json);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));

        for (var tentativo = 0; ; tentativo++)
        {
            var ora = tempo.GetUtcNow();
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            var doc = await db.Documenti.FirstOrDefaultAsync(d => d.Chiave == chiave, ct);

            bool cambiato;
            if (doc is null)
            {
                db.Documenti.Add(new Documento
                {
                    Chiave = chiave, Json = json, Hash = hash,
                    AggiornatoIl = ora, VerificatoIl = ora
                });
                cambiato = true;
            }
            else
            {
                cambiato = !doc.Hash.AsSpan().SequenceEqual(hash);
                if (cambiato)
                {
                    doc.Json = json;
                    doc.Hash = hash;
                    doc.AggiornatoIl = ora;
                }

                doc.VerificatoIl = ora;
                doc.UltimoErrore = null;
                doc.ErroreIl = null;
            }

            if (cambiato)
                db.Eventi.Add(new Evento { Tipo = Chiavi.TipoEvento(chiave), Chiave = chiave, CreatoIl = ora });

            try
            {
                await db.SaveChangesAsync(ct);
                return cambiato;
            }
            catch (DbUpdateException ex) when (doc is null && tentativo == 0 && EChiaveDuplicata(ex))
            {
                // API e worker hanno inserito la stessa chiave nello stesso istante:
                // ora la riga esiste, il secondo giro la aggiorna.
            }
        }
    }

    public async Task RegistraErroreAsync(string chiave, string errore, CancellationToken ct = default)
    {
        var ora = tempo.GetUtcNow();
        var testo = errore.Length > 500 ? errore[..500] : errore;

        await using var db = await fabbrica.CreateDbContextAsync(ct);
        await db.Documenti.Where(d => d.Chiave == chiave)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.UltimoErrore, testo)
                .SetProperty(d => d.ErroreIl, ora), ct);
    }

    private static bool EChiaveDuplicata(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2627 or 2601 };
}
