using System.Security.Cryptography.X509Certificates;
using Fitab.Sorgente;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fitab.Server.Dati;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra cio' che API e worker hanno in comune: database, archivio dei
    /// documenti, accesso a FITAB e cifratura dei dati personali.
    /// </summary>
    public static IServiceCollection AddFitabServer(this IServiceCollection services, IConfiguration config)
    {
        var connessione = config.GetConnectionString("FitabDb")
            ?? throw new InvalidOperationException(
                "Manca ConnectionStrings:FitabDb (in produzione: variabile ConnectionStrings__FitabDb).");

        services.AddDbContextFactory<FitabDb>(o => o.UseSqlServer(connessione, sql =>
        {
            sql.CommandTimeout(60);
            sql.MigrationsHistoryTable("__Migrazioni", "fitab");
        }));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<Archivio>();
        services.AddSingleton<FonteFitab>();

        services.AddFitabApi(o =>
        {
            o.UserAgent = config["Fitab:UserAgent"] ?? "FitabPonte/3.0 (+https://fitab.mazzuchelli.it)";
        });

        services.AddHttpClient(ArchivioAllegati.ClientHttp, h =>
        {
            h.Timeout = TimeSpan.FromSeconds(60);
            h.DefaultRequestHeaders.UserAgent.ParseAdd(
                config["Fitab:UserAgent"] ?? "FitabPonte/3.0 (+https://fitab.mazzuchelli.it)");
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<ArchivioAllegati>();

        AggiungiProtezione(services, config);
        services.AddSingleton<CifraturaDatiPersonali>();

        return services;
    }

    /// <summary>
    /// Data Protection condiviso fra API e worker: entrambi devono leggere il codice
    /// fiscale cifrato, quindi stesso nome applicazione e stessa cartella delle chiavi.
    /// Le chiavi a riposo sono protette con un certificato, se configurato, altrimenti
    /// con DPAPI a livello macchina (i due processi girano su srv-web con account diversi).
    /// </summary>
    private static void AggiungiProtezione(IServiceCollection services, IConfiguration config)
    {
        var dp = services.AddDataProtection()
            .SetApplicationName("Fitab")
            .SetDefaultKeyLifetime(TimeSpan.FromDays(90));

        var cartella = config["Protezione:CartellaChiavi"];
        if (string.IsNullOrWhiteSpace(cartella)) return; // sviluppo: chiavi del profilo utente

        dp.PersistKeysToFileSystem(new DirectoryInfo(cartella));

        var impronta = config["Protezione:Certificato"];
        if (!string.IsNullOrWhiteSpace(impronta))
        {
            using var archivio = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            archivio.Open(OpenFlags.ReadOnly);
            var certificato = archivio.Certificates
                .Find(X509FindType.FindByThumbprint, impronta, validOnly: false)
                .FirstOrDefault()
                ?? throw new InvalidOperationException($"Certificato {impronta} non trovato in LocalMachine\\My.");

            dp.ProtectKeysWithCertificate(certificato);
        }
        else if (OperatingSystem.IsWindows())
        {
            dp.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }
    }
}
