using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class ConciliacionViaje : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "modo_liquidacion",
                table: "viajes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Los viajes existentes, también los que llegaron de la app, siguen en modo Planilla.
                defaultValue: "Planilla");

            migrationBuilder.AddColumn<string>(
                name: "categoria_corregida",
                table: "soportes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "justificaciones_sin_soporte",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    viaje_id = table.Column<int>(type: "integer", nullable: false),
                    categoria = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    valor = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    texto = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    creada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    creada_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    anulada_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    anulada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    motivo_anulacion = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_justificaciones_sin_soporte", x => x.id);
                    table.CheckConstraint("ck_justificaciones_anulacion_completa", "(anulada_en IS NULL) = (motivo_anulacion IS NULL)");
                    table.CheckConstraint("ck_justificaciones_valor_positivo", "valor > 0");
                    table.ForeignKey(
                        name: "FK_justificaciones_sin_soporte_usuarios_anulada_por_usuario_id",
                        column: x => x.anulada_por_usuario_id,
                        principalTable: "usuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_justificaciones_sin_soporte_usuarios_creada_por_usuario_id",
                        column: x => x.creada_por_usuario_id,
                        principalTable: "usuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_justificaciones_sin_soporte_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_justificaciones_sin_soporte_anulada_por_usuario_id",
                table: "justificaciones_sin_soporte",
                column: "anulada_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "IX_justificaciones_sin_soporte_creada_por_usuario_id",
                table: "justificaciones_sin_soporte",
                column: "creada_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_justificaciones_viaje",
                table: "justificaciones_sin_soporte",
                column: "viaje_id");

            // Las justificaciones se anulan, nunca se borran.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION justificaciones_sin_borrado() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Las justificaciones sin soporte se anulan, no se borran (operación % rechazada).', TG_OP;
END;
$$;

CREATE TRIGGER trg_justificaciones_sin_delete
    BEFORE DELETE ON justificaciones_sin_soporte
    FOR EACH ROW EXECUTE FUNCTION justificaciones_sin_borrado();

CREATE TRIGGER trg_justificaciones_sin_truncate
    BEFORE TRUNCATE ON justificaciones_sin_soporte
    FOR EACH STATEMENT EXECUTE FUNCTION justificaciones_sin_borrado();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_justificaciones_sin_truncate ON justificaciones_sin_soporte;
DROP TRIGGER IF EXISTS trg_justificaciones_sin_delete ON justificaciones_sin_soporte;
DROP FUNCTION IF EXISTS justificaciones_sin_borrado();
");

            migrationBuilder.DropTable(
                name: "justificaciones_sin_soporte");

            migrationBuilder.DropColumn(
                name: "modo_liquidacion",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "categoria_corregida",
                table: "soportes");
        }
    }
}
