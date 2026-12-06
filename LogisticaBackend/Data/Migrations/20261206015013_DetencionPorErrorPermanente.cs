using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <summary>
    /// H24: un elemento también se detiene por un error permanente al guardarlo. H38: los fallos
    /// transitorios seguidos de cada elemento se cuentan, con un tope.
    /// </summary>
    public partial class DetencionPorErrorPermanente : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "error",
                table: "elementos_detenidos_sharepoint",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "motivo",
                table: "elementos_detenidos_sharepoint",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "EdicionAjena"); // las detenidas hasta ahora son todas por edición ajena

            migrationBuilder.CreateTable(
                name: "fallos_transitorios_sharepoint",
                columns: table => new
                {
                    lista = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false),
                    consecutivos = table.Column<int>(type: "integer", nullable: false),
                    ultimo_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    actualizado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fallos_transitorios_sharepoint", x => new { x.lista, x.sp_item_id });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fallos_transitorios_sharepoint");

            migrationBuilder.DropColumn(
                name: "error",
                table: "elementos_detenidos_sharepoint");

            migrationBuilder.DropColumn(
                name: "motivo",
                table: "elementos_detenidos_sharepoint");
        }
    }
}
