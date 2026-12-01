using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class VinculoMicrosoftYCamposViaje : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "anticipo_declarado",
                table: "viajes",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "sp_item_id",
                table: "viajes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "entra_object_id",
                table: "conductores",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_viajes_sp_item_id",
                table: "viajes",
                column: "sp_item_id",
                unique: true,
                filter: "sp_item_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_viajes_anticipo_declarado_no_negativo",
                table: "viajes",
                sql: "anticipo_declarado IS NULL OR anticipo_declarado >= 0");

            migrationBuilder.CreateIndex(
                name: "ux_conductores_entra_object_id",
                table: "conductores",
                column: "entra_object_id",
                unique: true,
                filter: "entra_object_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_viajes_sp_item_id",
                table: "viajes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_viajes_anticipo_declarado_no_negativo",
                table: "viajes");

            migrationBuilder.DropIndex(
                name: "ux_conductores_entra_object_id",
                table: "conductores");

            migrationBuilder.DropColumn(
                name: "anticipo_declarado",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "sp_item_id",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "entra_object_id",
                table: "conductores");
        }
    }
}
