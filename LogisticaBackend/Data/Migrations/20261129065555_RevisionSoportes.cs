using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class RevisionSoportes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "aceptado_en",
                table: "soportes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "aceptado_por_usuario_id",
                table: "soportes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "justificacion_aceptacion",
                table: "soportes",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "rechazado_en",
                table: "soportes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rechazado_por_usuario_id",
                table: "soportes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_soportes_aceptado_por_usuario_id",
                table: "soportes",
                column: "aceptado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "IX_soportes_rechazado_por_usuario_id",
                table: "soportes",
                column: "rechazado_por_usuario_id");

            migrationBuilder.AddForeignKey(
                name: "FK_soportes_usuarios_aceptado_por_usuario_id",
                table: "soportes",
                column: "aceptado_por_usuario_id",
                principalTable: "usuarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_soportes_usuarios_rechazado_por_usuario_id",
                table: "soportes",
                column: "rechazado_por_usuario_id",
                principalTable: "usuarios",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_soportes_usuarios_aceptado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropForeignKey(
                name: "FK_soportes_usuarios_rechazado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "IX_soportes_aceptado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropIndex(
                name: "IX_soportes_rechazado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "aceptado_en",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "aceptado_por_usuario_id",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "justificacion_aceptacion",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "rechazado_en",
                table: "soportes");

            migrationBuilder.DropColumn(
                name: "rechazado_por_usuario_id",
                table: "soportes");
        }
    }
}
