using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class AppConductores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "ux_reportes_conductor_sp_item_id",
                table: "reportes_conductor");

            migrationBuilder.AlterColumn<int>(
                name: "sp_item_id",
                table: "reportes_conductor",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<DateTime>(
                name: "consentimiento_aceptado_en",
                table: "conductores",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "usuario_id",
                table: "conductores",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "version_consentimiento",
                table: "conductores",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes",
                sql: "(origen = 'AppConductor' AND canal_recepcion IS NULL AND cargado_por_usuario_id IS NULL) OR (origen = 'CargadoPorOficina' AND sp_item_id IS NULL AND canal_recepcion IS NOT NULL AND cargado_por_usuario_id IS NOT NULL AND cargado_en IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_reportes_conductor_sp_item_id",
                table: "reportes_conductor",
                column: "sp_item_id",
                unique: true,
                filter: "sp_item_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_conductores_usuario_id",
                table: "conductores",
                column: "usuario_id",
                unique: true,
                filter: "usuario_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_conductores_consentimiento_completo",
                table: "conductores",
                sql: "(version_consentimiento IS NULL) = (consentimiento_aceptado_en IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_conductores_usuarios_usuario_id",
                table: "conductores",
                column: "usuario_id",
                principalTable: "usuarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // El rol de la app web. El inicializador también lo crea, pero así queda listo con la migración.
            migrationBuilder.Sql("""
                INSERT INTO roles ("Id", "Name", "NormalizedName", "ConcurrencyStamp")
                SELECT gen_random_uuid(), 'Conductor', 'CONDUCTOR', gen_random_uuid()::text
                WHERE NOT EXISTS (SELECT 1 FROM roles WHERE "NormalizedName" = 'CONDUCTOR');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Falla a propósito si ya hay reportes o soportes de la app web: sp_item_id volvería a ser obligatorio.
            migrationBuilder.Sql("""DELETE FROM roles WHERE "NormalizedName" = 'CONDUCTOR' AND NOT EXISTS (SELECT 1 FROM usuarios_roles ur JOIN roles r ON r."Id" = ur."RoleId" WHERE r."NormalizedName" = 'CONDUCTOR');""");

            migrationBuilder.DropForeignKey(
                name: "FK_conductores_usuarios_usuario_id",
                table: "conductores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "ux_reportes_conductor_sp_item_id",
                table: "reportes_conductor");

            migrationBuilder.DropIndex(
                name: "ux_conductores_usuario_id",
                table: "conductores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_conductores_consentimiento_completo",
                table: "conductores");

            migrationBuilder.DropColumn(
                name: "consentimiento_aceptado_en",
                table: "conductores");

            migrationBuilder.DropColumn(
                name: "usuario_id",
                table: "conductores");

            migrationBuilder.DropColumn(
                name: "version_consentimiento",
                table: "conductores");

            migrationBuilder.AlterColumn<int>(
                name: "sp_item_id",
                table: "reportes_conductor",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes",
                sql: "(origen = 'AppConductor' AND sp_item_id IS NOT NULL AND canal_recepcion IS NULL AND cargado_por_usuario_id IS NULL) OR (origen = 'CargadoPorOficina' AND sp_item_id IS NULL AND canal_recepcion IS NOT NULL AND cargado_por_usuario_id IS NOT NULL AND cargado_en IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_reportes_conductor_sp_item_id",
                table: "reportes_conductor",
                column: "sp_item_id",
                unique: true);
        }
    }
}
