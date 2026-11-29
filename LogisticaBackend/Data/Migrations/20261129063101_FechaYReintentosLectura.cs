using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class FechaYReintentosLectura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "fecha_factura",
                table: "soportes",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "intentos_lectura",
                table: "soportes",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "numero_factura",
                table: "soportes",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_soportes_pendientes_lectura",
                table: "soportes",
                columns: new[] { "intentos_lectura", "id" },
                filter: "estado = 'Recibido'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_soportes_pendientes_lectura",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "fecha_factura",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "intentos_lectura",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "numero_factura",
                table: "soportes");
        }
    }
}
