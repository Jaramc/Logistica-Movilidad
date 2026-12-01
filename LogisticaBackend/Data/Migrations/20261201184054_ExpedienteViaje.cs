using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExpedienteViaje : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "expediente_pendiente",
                table: "viajes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "expedientes_viaje",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    viaje_id = table.Column<int>(type: "integer", nullable: false),
                    numero = table.Column<int>(type: "integer", nullable: false),
                    json = table.Column<string>(type: "text", nullable: false),
                    sha256_json = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ruta_pdf = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    sha256_pdf = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    tamano_pdf = table.Column<long>(type: "bigint", nullable: false),
                    generado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_expedientes_viaje", x => x.id);
                    table.CheckConstraint("ck_expedientes_numero", "numero >= 1");
                    table.CheckConstraint("ck_expedientes_sha256_json", "sha256_json ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_expedientes_sha256_pdf", "sha256_pdf ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "FK_expedientes_viaje_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_expedientes_viaje_numero",
                table: "expedientes_viaje",
                columns: new[] { "viaje_id", "numero" },
                unique: true);

            // expedientes_viaje es de solo inserción, como movimientos_saldo y soporte_archivos: un
            // expediente generado nunca se modifica ni se borra (reabrir y aprobar genera otro).
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION expedientes_viaje_solo_insercion() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'La tabla expedientes_viaje es de solo inserción (operación % rechazada).', TG_OP;
END;
$$;

CREATE TRIGGER trg_expedientes_viaje_sin_update_delete
    BEFORE UPDATE OR DELETE ON expedientes_viaje
    FOR EACH ROW EXECUTE FUNCTION expedientes_viaje_solo_insercion();

CREATE TRIGGER trg_expedientes_viaje_sin_truncate
    BEFORE TRUNCATE ON expedientes_viaje
    FOR EACH STATEMENT EXECUTE FUNCTION expedientes_viaje_solo_insercion();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_expedientes_viaje_sin_truncate ON expedientes_viaje;
DROP TRIGGER IF EXISTS trg_expedientes_viaje_sin_update_delete ON expedientes_viaje;
DROP FUNCTION IF EXISTS expedientes_viaje_solo_insercion();
");

            migrationBuilder.DropTable(
                name: "expedientes_viaje");

            migrationBuilder.DropColumn(
                name: "expediente_pendiente",
                table: "viajes");
        }
    }
}
