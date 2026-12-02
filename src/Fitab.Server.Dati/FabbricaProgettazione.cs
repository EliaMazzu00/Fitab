using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Fitab.Server.Dati;

/// <summary>
/// Usata solo da <c>dotnet ef</c> per creare migrazioni e script SQL: non serve un
/// database vero, basta un provider SQL Server configurato.
/// </summary>
public sealed class FabbricaProgettazione : IDesignTimeDbContextFactory<FitabDb>
{
    public FitabDb CreateDbContext(string[] args)
    {
        var connessione = Environment.GetEnvironmentVariable("ConnectionStrings__FitabDb")
            ?? "Server=(localdb)\\MSSQLLocalDB;Database=FitabDb;Trusted_Connection=True;TrustServerCertificate=True";

        var opzioni = new DbContextOptionsBuilder<FitabDb>()
            .UseSqlServer(connessione, sql => sql.MigrationsHistoryTable("__Migrazioni", "fitab"))
            .Options;

        return new FitabDb(opzioni);
    }
}
