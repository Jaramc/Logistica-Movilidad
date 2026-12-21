using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <summary>
    /// La oficina carga soportes desde el panel: sp_item_id de soportes pasa a ser opcional (índice único
    /// filtrado), los soportes dicen su origen (todos los existentes: AppConductor) y los viajes dicen dónde se
    /// abrieron (canal_creacion: AppConductor si tienen elemento en SharePoint, Panel si no). Ningún dato
    /// existente se borra ni cambia de valor.
    /// </summary>
    public partial class CargaDesdeOficina : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_soportes_sp_item_id",
                table: "soportes");

            migrationBuilder.AddColumn<string>(
                name: "canal_creacion",
                table: "viajes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Panel");

            // Los viajes con elemento en la lista Viajes se abrieron desde la app.
            migrationBuilder.Sql("UPDATE viajes SET canal_creacion = 'AppConductor' WHERE sp_item_id IS NOT NULL;");

            migrationBuilder.AlterColumn<int>(
                name: "sp_item_id",
                table: "soportes",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<DateTime>(
                name: "borrado_en",
                table: "soportes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "borrado_por_usuario_id",
                table: "soportes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "canal_recepcion",
                table: "soportes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "cargado_en",
                table: "soportes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cargado_por_usuario_id",
                table: "soportes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "fecha_aproximada",
                table: "soportes",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "nota_carga",
                table: "soportes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origen",
                table: "soportes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "AppConductor");

            migrationBuilder.CreateIndex(
                name: "IX_soportes_borrado_por_usuario_id",
                table: "soportes",
                column: "borrado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "IX_soportes_cargado_por_usuario_id",
                table: "soportes",
                column: "cargado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ux_soportes_sp_item_id",
                table: "soportes",
                column: "sp_item_id",
                unique: true,
                filter: "sp_item_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_soportes_borrado_rechazado",
                table: "soportes",
                sql: "borrado_en IS NULL OR (estado = 'Rechazado' AND origen = 'CargadoPorOficina')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes",
                sql: "(origen = 'AppConductor' AND sp_item_id IS NOT NULL AND canal_recepcion IS NULL AND cargado_por_usuario_id IS NULL) OR (origen = 'CargadoPorOficina' AND sp_item_id IS NULL AND canal_recepcion IS NOT NULL AND cargado_por_usuario_id IS NOT NULL AND cargado_en IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_soportes_usuarios_borrado_por_usuario_id",
                table: "soportes",
                column: "borrado_por_usuario_id",
                principalTable: "usuarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_soportes_usuarios_cargado_por_usuario_id",
                table: "soportes",
                column: "cargado_por_usuario_id",
                principalTable: "usuarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Volver atrás con soportes cargados por la oficina falla al poner sp_item_id NOT NULL: es a propósito,
            // esos soportes no tienen elemento en SharePoint y no se pueden perder en silencio.
            migrationBuilder.DropForeignKey(
                name: "FK_soportes_usuarios_borrado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropForeignKey(
                name: "FK_soportes_usuarios_cargado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "IX_soportes_borrado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "IX_soportes_cargado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "ux_soportes_sp_item_id",
                table: "soportes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_soportes_borrado_rechazado",
                table: "soportes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_soportes_origen_coherente",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "canal_creacion",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "borrado_en",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "borrado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "canal_recepcion",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "cargado_en",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "cargado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "fecha_aproximada",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "nota_carga",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "origen",
                table: "soportes");

            migrationBuilder.AlterColumn<int>(
                name: "sp_item_id",
                table: "soportes",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_soportes_sp_item_id",
                table: "soportes",
                column: "sp_item_id",
                unique: true);
        }
    }
}
