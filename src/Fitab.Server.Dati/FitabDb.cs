using Fitab.Server.Dati.Entita;
using Microsoft.EntityFrameworkCore;

namespace Fitab.Server.Dati;

public sealed class FitabDb(DbContextOptions<FitabDb> options) : DbContext(options)
{
    public DbSet<Documento> Documenti => Set<Documento>();
    public DbSet<VoceClassificaDb> VociClassifica => Set<VoceClassificaDb>();
    public DbSet<StoricoClassifica> StoricoClassifica => Set<StoricoClassifica>();
    public DbSet<LiveArchivio> LiveArchivio => Set<LiveArchivio>();
    public DbSet<Allegato> Allegati => Set<Allegato>();
    public DbSet<Evento> Eventi => Set<Evento>();
    public DbSet<StatoLavoroDb> StatoLavori => Set<StatoLavoroDb>();

    public DbSet<Utente> Utenti => Set<Utente>();
    public DbSet<Sessione> Sessioni => Set<Sessione>();
    public DbSet<DatoPersonale> DatiPersonali => Set<DatoPersonale>();
    public DbSet<TentativoAccesso> TentativiAccesso => Set<TentativoAccesso>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // --- fitab ----------------------------------------------------------

        b.Entity<Documento>(e =>
        {
            e.ToTable("Documento", "fitab");
            e.HasKey(x => x.Chiave);
            e.Property(x => x.Chiave).HasMaxLength(300).IsUnicode(false);
            e.Property(x => x.Hash).HasMaxLength(32).IsFixedLength();
            e.Property(x => x.UltimoErrore).HasMaxLength(500);
        });

        b.Entity<VoceClassificaDb>(e =>
        {
            e.ToTable("ClassificaVoce", "fitab");
            e.Property(x => x.Tessera).HasMaxLength(20).IsUnicode(false);
            e.Property(x => x.CognomeNome).HasMaxLength(120);
            e.Property(x => x.Circolo).HasMaxLength(200);
            e.Property(x => x.Regione).HasMaxLength(60);
            e.Property(x => x.Provincia).HasMaxLength(60);
            e.HasIndex(x => new { x.Tipo, x.Posizione });
            e.HasIndex(x => new { x.Tipo, x.Tessera });
            e.HasIndex(x => new { x.Tipo, x.CognomeNome });
        });

        b.Entity<StoricoClassifica>(e =>
        {
            e.ToTable("ClassificaStorico", "fitab");
            e.HasKey(x => new { x.Tipo, x.Tessera, x.Data });
            e.Property(x => x.Tessera).HasMaxLength(20).IsUnicode(false);
        });

        b.Entity<LiveArchivio>(e =>
        {
            e.ToTable("LiveArchivio", "fitab");
            e.HasKey(x => x.Codice);
            e.Property(x => x.Codice).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => x.Data);
            e.HasIndex(x => x.IdCircolo);
        });

        b.Entity<Allegato>(e =>
        {
            e.ToTable("Allegato", "fitab");
            e.HasKey(x => new { x.Tipo, x.NomeFile });
            e.Property(x => x.Tipo).HasMaxLength(20).IsUnicode(false);
            e.Property(x => x.NomeFile).HasMaxLength(150);
            e.Property(x => x.Hash).HasMaxLength(32).IsFixedLength();
        });

        b.Entity<Evento>(e =>
        {
            e.ToTable("Evento", "fitab");
            e.Property(x => x.Tipo).HasMaxLength(50).IsUnicode(false);
            e.Property(x => x.Chiave).HasMaxLength(300).IsUnicode(false);
            e.HasIndex(x => x.CreatoIl);
        });

        b.Entity<StatoLavoroDb>(e =>
        {
            e.ToTable("StatoLavoro", "fitab");
            e.HasKey(x => x.Nome);
            e.Property(x => x.Nome).HasMaxLength(60).IsUnicode(false);
            e.Property(x => x.UltimoErrore).HasMaxLength(500);
        });

        // --- app ------------------------------------------------------------

        b.Entity<Utente>(e =>
        {
            e.ToTable("Utente", "app");
            e.Property(x => x.Tessera).HasMaxLength(20).IsUnicode(false);
            e.HasIndex(x => x.Tessera).IsUnique();
            e.Property(x => x.Nominativo).HasMaxLength(120);
            e.Property(x => x.Tipo).HasMaxLength(60);
            e.Property(x => x.Associazione).HasMaxLength(200);
            e.Property(x => x.DataValidita).HasMaxLength(30);
            e.Property(x => x.CodiceFiscaleCifrato).HasMaxLength(1000).IsUnicode(false);
            e.HasIndex(x => x.UltimoAccesso);
        });

        b.Entity<Sessione>(e =>
        {
            e.ToTable("Sessione", "app");
            e.Property(x => x.HashToken).HasMaxLength(32).IsFixedLength();
            e.HasIndex(x => x.HashToken).IsUnique();
            e.HasIndex(x => x.Famiglia);
            e.HasIndex(x => x.ScadeIl);
            e.Property(x => x.Dispositivo).HasMaxLength(10).IsUnicode(false);
            e.HasOne(x => x.Utente).WithMany(u => u.Sessioni)
             .HasForeignKey(x => x.UtenteId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DatoPersonale>(e =>
        {
            e.ToTable("DatoPersonale", "app");
            e.HasKey(x => new { x.UtenteId, x.Chiave });
            e.Property(x => x.Chiave).HasMaxLength(60).IsUnicode(false);
            e.HasOne<Utente>().WithMany().HasForeignKey(x => x.UtenteId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TentativoAccesso>(e =>
        {
            e.ToTable("TentativoAccesso", "app");
            e.Property(x => x.Tessera).HasMaxLength(20).IsUnicode(false);
            e.Property(x => x.Origine).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => new { x.Tessera, x.Momento });
            e.HasIndex(x => new { x.Origine, x.Momento });
        });
    }
}
