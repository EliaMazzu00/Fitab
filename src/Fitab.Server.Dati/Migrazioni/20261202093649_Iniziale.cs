using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fitab.Server.Dati.Migrazioni
{
    /// <inheritdoc />
    public partial class Iniziale : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "fitab");

            migrationBuilder.EnsureSchema(
                name: "app");

            migrationBuilder.CreateTable(
                name: "Allegato",
                schema: "fitab",
                columns: table => new
                {
                    Tipo = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    NomeFile = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Dimensione = table.Column<long>(type: "bigint", nullable: false),
                    Hash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: true),
                    ScaricatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Allegato", x => new { x.Tipo, x.NomeFile });
                });

            migrationBuilder.CreateTable(
                name: "ClassificaStorico",
                schema: "fitab",
                columns: table => new
                {
                    Tipo = table.Column<int>(type: "int", nullable: false),
                    Tessera = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Data = table.Column<DateOnly>(type: "date", nullable: false),
                    Posizione = table.Column<int>(type: "int", nullable: false),
                    Punti = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClassificaStorico", x => new { x.Tipo, x.Tessera, x.Data });
                });

            migrationBuilder.CreateTable(
                name: "ClassificaVoce",
                schema: "fitab",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Tipo = table.Column<int>(type: "int", nullable: false),
                    Posizione = table.Column<int>(type: "int", nullable: false),
                    Tessera = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    CognomeNome = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Punti = table.Column<int>(type: "int", nullable: false),
                    IdCircolo = table.Column<int>(type: "int", nullable: false),
                    Circolo = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Regione = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Provincia = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Categoria = table.Column<int>(type: "int", nullable: false),
                    AggiornataIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClassificaVoce", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Documento",
                schema: "fitab",
                columns: table => new
                {
                    Chiave = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: false),
                    Json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Hash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    AggiornatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    VerificatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UltimoErrore = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ErroreIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Documento", x => x.Chiave);
                });

            migrationBuilder.CreateTable(
                name: "Evento",
                schema: "fitab",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Tipo = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Chiave = table.Column<string>(type: "varchar(300)", unicode: false, maxLength: 300, nullable: false),
                    CreatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Evento", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LiveArchivio",
                schema: "fitab",
                columns: table => new
                {
                    Codice = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Data = table.Column<DateOnly>(type: "date", nullable: true),
                    IdCircolo = table.Column<int>(type: "int", nullable: false),
                    Json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PrimaVista = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UltimaVista = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiveArchivio", x => x.Codice);
                });

            migrationBuilder.CreateTable(
                name: "StatoLavoro",
                schema: "fitab",
                columns: table => new
                {
                    Nome = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    UltimoAvvio = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UltimoSuccesso = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UltimoErrore = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ErroreIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DurataMs = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StatoLavoro", x => x.Nome);
                });

            migrationBuilder.CreateTable(
                name: "TentativoAccesso",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Tessera = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Origine = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Momento = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Riuscito = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TentativoAccesso", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Utente",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Tessera = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Nominativo = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Tipo = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    IdCircolo = table.Column<int>(type: "int", nullable: false),
                    Associazione = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DataValidita = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CodiceFiscaleCifrato = table.Column<string>(type: "varchar(1000)", unicode: false, maxLength: 1000, nullable: true),
                    ConsensoVersione = table.Column<int>(type: "int", nullable: true),
                    ConsensoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UltimoAccesso = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Utente", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DatoPersonale",
                schema: "app",
                columns: table => new
                {
                    UtenteId = table.Column<int>(type: "int", nullable: false),
                    Chiave = table.Column<string>(type: "varchar(60)", unicode: false, maxLength: 60, nullable: false),
                    Json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AggiornatoIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DatoPersonale", x => new { x.UtenteId, x.Chiave });
                    table.ForeignKey(
                        name: "FK_DatoPersonale_Utente_UtenteId",
                        column: x => x.UtenteId,
                        principalSchema: "app",
                        principalTable: "Utente",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Sessione",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UtenteId = table.Column<int>(type: "int", nullable: false),
                    Famiglia = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HashToken = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    Dispositivo = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    CreataIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ScadeIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UsataIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevocataIl = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sessione", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Sessione_Utente_UtenteId",
                        column: x => x.UtenteId,
                        principalSchema: "app",
                        principalTable: "Utente",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClassificaVoce_Tipo_CognomeNome",
                schema: "fitab",
                table: "ClassificaVoce",
                columns: new[] { "Tipo", "CognomeNome" });

            migrationBuilder.CreateIndex(
                name: "IX_ClassificaVoce_Tipo_Posizione",
                schema: "fitab",
                table: "ClassificaVoce",
                columns: new[] { "Tipo", "Posizione" });

            migrationBuilder.CreateIndex(
                name: "IX_ClassificaVoce_Tipo_Tessera",
                schema: "fitab",
                table: "ClassificaVoce",
                columns: new[] { "Tipo", "Tessera" });

            migrationBuilder.CreateIndex(
                name: "IX_Evento_CreatoIl",
                schema: "fitab",
                table: "Evento",
                column: "CreatoIl");

            migrationBuilder.CreateIndex(
                name: "IX_LiveArchivio_Data",
                schema: "fitab",
                table: "LiveArchivio",
                column: "Data");

            migrationBuilder.CreateIndex(
                name: "IX_LiveArchivio_IdCircolo",
                schema: "fitab",
                table: "LiveArchivio",
                column: "IdCircolo");

            migrationBuilder.CreateIndex(
                name: "IX_Sessione_Famiglia",
                schema: "app",
                table: "Sessione",
                column: "Famiglia");

            migrationBuilder.CreateIndex(
                name: "IX_Sessione_HashToken",
                schema: "app",
                table: "Sessione",
                column: "HashToken",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Sessione_ScadeIl",
                schema: "app",
                table: "Sessione",
                column: "ScadeIl");

            migrationBuilder.CreateIndex(
                name: "IX_Sessione_UtenteId",
                schema: "app",
                table: "Sessione",
                column: "UtenteId");

            migrationBuilder.CreateIndex(
                name: "IX_TentativoAccesso_Origine_Momento",
                schema: "app",
                table: "TentativoAccesso",
                columns: new[] { "Origine", "Momento" });

            migrationBuilder.CreateIndex(
                name: "IX_TentativoAccesso_Tessera_Momento",
                schema: "app",
                table: "TentativoAccesso",
                columns: new[] { "Tessera", "Momento" });

            migrationBuilder.CreateIndex(
                name: "IX_Utente_Tessera",
                schema: "app",
                table: "Utente",
                column: "Tessera",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Utente_UltimoAccesso",
                schema: "app",
                table: "Utente",
                column: "UltimoAccesso");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Allegato",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "ClassificaStorico",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "ClassificaVoce",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "DatoPersonale",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Documento",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "Evento",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "LiveArchivio",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "Sessione",
                schema: "app");

            migrationBuilder.DropTable(
                name: "StatoLavoro",
                schema: "fitab");

            migrationBuilder.DropTable(
                name: "TentativoAccesso",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Utente",
                schema: "app");
        }
    }
}
