using System.Data;
using System.Diagnostics;
using Fitab.Server.Dati;
using Fitab.Server.Dati.Entita;
using Fitab.Server.Sync.Lavori;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Sync;

/// <summary>
/// Esegue i lavori di sincronizzazione, ciascuno col proprio ritmo.
/// <para>
/// Gira in una sola istanza: all'avvio prende un lock applicativo su SQL Server
/// (<c>sp_getapplock</c>) e lo tiene finche' il processo vive. Una seconda copia del
/// servizio, avviata per errore, resta in attesa invece di raddoppiare il traffico
/// verso FITAB.
/// </para>
/// </summary>
public sealed class Pianificatore(
    IEnumerable<Lavoro> lavori,
    IDbContextFactory<FitabDb> fabbrica,
    IConfiguration config,
    TimeProvider tempo,
    ILogger<Pianificatore> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await using var lock_ = await PrendiLockAsync(ct);
        if (lock_ is null) return;

        log.LogInformation("Sincronizzazione avviata: {Lavori}", string.Join(", ", lavori.Select(l => l.Nome)));

        await Task.WhenAll(lavori.Select(l => CicloAsync(l, ct)));
    }

    private async Task<SqlConnection?> PrendiLockAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var connessione = new SqlConnection(config.GetConnectionString("FitabDb"));
            try
            {
                await connessione.OpenAsync(ct);
                await using var cmd = connessione.CreateCommand();
                cmd.CommandText = "sp_getapplock";
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.AddWithValue("@Resource", "Fitab.Server.Sync");
                cmd.Parameters.AddWithValue("@LockMode", "Exclusive");
                cmd.Parameters.AddWithValue("@LockOwner", "Session");
                cmd.Parameters.AddWithValue("@LockTimeout", 0);
                var esito = cmd.Parameters.Add("@ret", SqlDbType.Int);
                esito.Direction = ParameterDirection.ReturnValue;
                await cmd.ExecuteNonQueryAsync(ct);

                if ((int)esito.Value >= 0) return connessione;

                log.LogWarning("Un'altra istanza della sincronizzazione e' attiva: attendo.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Database non raggiungibile, riprovo fra un minuto.");
            }

            await connessione.DisposeAsync();
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return null;
    }

    private async Task CicloAsync(Lavoro lavoro, CancellationToken ct)
    {
        var errori = 0;
        DateTimeOffset? ultimoSuccesso = await LeggiUltimoSuccessoAsync(lavoro.Nome, ct);

        while (!ct.IsCancellationRequested)
        {
            var ora = tempo.GetUtcNow();
            var prossimo = errori == 0
                ? lavoro.ProssimoAvvio(ultimoSuccesso, ora)
                : ora + Attesa(errori, lavoro.Intervallo);

            var attesa = prossimo - ora;
            if (attesa > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(attesa, tempo, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            var cronometro = Stopwatch.StartNew();
            var avvio = tempo.GetUtcNow();
            try
            {
                await lavoro.EseguiAsync(ct);
                errori = 0;
                ultimoSuccesso = avvio;
                await RegistraAsync(lavoro.Nome, avvio, cronometro.Elapsed, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                errori++;
                log.LogWarning(ex, "Lavoro {Lavoro} fallito ({Errori} di fila)", lavoro.Nome, errori);
                await RegistraAsync(lavoro.Nome, avvio, cronometro.Elapsed, FonteFitab.Descrivi(ex));
            }
        }
    }

    /// <summary>Attesa dopo errori consecutivi: cresce fino a 30 minuti.</summary>
    private static TimeSpan Attesa(int errori, TimeSpan intervallo)
    {
        var base_ = intervallo < TimeSpan.FromMinutes(1) ? intervallo : TimeSpan.FromMinutes(1);
        var attesa = base_ * Math.Pow(2, Math.Min(errori, 6));
        return attesa > TimeSpan.FromMinutes(30) ? TimeSpan.FromMinutes(30) : attesa;
    }

    private async Task<DateTimeOffset?> LeggiUltimoSuccessoAsync(string nome, CancellationToken ct)
    {
        try
        {
            await using var db = await fabbrica.CreateDbContextAsync(ct);
            return await db.StatoLavori.Where(s => s.Nome == nome)
                .Select(s => s.UltimoSuccesso).FirstOrDefaultAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Stato del lavoro {Lavoro} non leggibile", nome);
            return null;
        }
    }

    private async Task RegistraAsync(string nome, DateTimeOffset avvio, TimeSpan durata, string? errore)
    {
        try
        {
            await using var db = await fabbrica.CreateDbContextAsync();
            var stato = await db.StatoLavori.FindAsync(nome);
            if (stato is null)
            {
                stato = new StatoLavoroDb { Nome = nome };
                db.StatoLavori.Add(stato);
            }

            stato.UltimoAvvio = avvio;
            stato.DurataMs = (int)Math.Min(durata.TotalMilliseconds, int.MaxValue);

            if (errore is null)
            {
                stato.UltimoSuccesso = avvio;
                stato.UltimoErrore = null;
                stato.ErroreIl = null;
            }
            else
            {
                stato.UltimoErrore = errore.Length > 500 ? errore[..500] : errore;
                stato.ErroreIl = tempo.GetUtcNow();
            }

            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Impossibile registrare lo stato di {Lavoro}", nome);
        }
    }
}
