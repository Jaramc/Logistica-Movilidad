using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class EdicionesAjenasSharePoint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "elementos_detenidos_sharepoint",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    lista = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false),
                    creado_por = table.Column<Guid>(type: "uuid", nullable: false),
                    ediciones = table.Column<string>(type: "jsonb", nullable: false),
                    ultima_version_ajena = table.Column<decimal>(type: "numeric(10,1)", precision: 10, scale: 1, nullable: false),
                    detenido_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    liberado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    liberado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    comentario_liberacion = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    procesado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_elementos_detenidos_sharepoint", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "versiones_sharepoint_procesadas",
                columns: table => new
                {
                    lista = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false),
                    ultima_version = table.Column<decimal>(type: "numeric(10,1)", precision: 10, scale: 1, nullable: false),
                    actualizado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_versiones_sharepoint_procesadas", x => new { x.lista, x.sp_item_id });
                });

            migrationBuilder.CreateIndex(
                name: "ux_elementos_detenidos_vigentes",
                table: "elementos_detenidos_sharepoint",
                columns: new[] { "lista", "sp_item_id" },
                unique: true,
                filter: "liberado_en IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "elementos_detenidos_sharepoint");

            migrationBuilder.DropTable(
                name: "versiones_sharepoint_procesadas");
        }
    }
}
