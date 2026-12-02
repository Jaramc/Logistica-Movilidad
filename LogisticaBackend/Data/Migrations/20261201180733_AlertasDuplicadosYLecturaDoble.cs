using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class AlertasDuplicadosYLecturaDoble : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "fecha_impresa",
                table: "soportes",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "nit_comprador",
                table: "soportes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "nit_impreso",
                table: "soportes",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "qr_sin_comparar",
                table: "soportes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "valor_impreso",
                table: "soportes",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "phash",
                table: "soporte_archivos",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "fecha_impresa",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "nit_comprador",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "nit_impreso",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "qr_sin_comparar",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "valor_impreso",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "phash",
                table: "soporte_archivos");
        }
    }
}
