using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class AlertasViaje : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "alertas_viaje",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    viaje_id = table.Column<int>(type: "integer", nullable: false),
                    soporte_id = table.Column<int>(type: "integer", nullable: true),
                    codigo = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    clave = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    nivel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    detalle = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    valores_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    estado = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    decidida_por = table.Column<Guid>(type: "uuid", nullable: true),
                    decidida_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    comentario = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    creada_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    actualizada_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_alertas_viaje", x => x.id);
                    table.CheckConstraint("ck_alertas_codigo", "codigo ~ '^A[0-9]{2}$'");
                    table.CheckConstraint("ck_alertas_decision", "estado IN ('Abierta', 'Resuelta') OR (decidida_en IS NOT NULL AND comentario IS NOT NULL)");
                    table.CheckConstraint("ck_alertas_valores_hash", "valores_hash ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "FK_alertas_viaje_soportes_soporte_id",
                        column: x => x.soporte_id,
                        principalTable: "soportes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_alertas_viaje_usuarios_decidida_por",
                        column: x => x.decidida_por,
                        principalTable: "usuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_alertas_viaje_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_alertas_estado",
                table: "alertas_viaje",
                column: "estado");

            migrationBuilder.CreateIndex(
                name: "IX_alertas_viaje_decidida_por",
                table: "alertas_viaje",
                column: "decidida_por");

            migrationBuilder.CreateIndex(
                name: "IX_alertas_viaje_soporte_id",
                table: "alertas_viaje",
                column: "soporte_id");

            migrationBuilder.CreateIndex(
                name: "ux_alertas_viaje_clave",
                table: "alertas_viaje",
                columns: new[] { "viaje_id", "clave" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "alertas_viaje");
        }
    }
}
