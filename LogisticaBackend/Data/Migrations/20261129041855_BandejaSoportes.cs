using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class BandejaSoportes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "perfiles_sharepoint",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    conductor_id = table.Column<int>(type: "integer", nullable: false),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_perfiles_sharepoint", x => x.id);
                    table.ForeignKey(
                        name: "FK_perfiles_sharepoint_conductores_conductor_id",
                        column: x => x.conductor_id,
                        principalTable: "conductores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "publicaciones_pendientes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    conductor_id = table.Column<int>(type: "integer", nullable: false),
                    motivo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    creado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    publicado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_publicaciones_pendientes", x => x.id);
                    table.ForeignKey(
                        name: "FK_publicaciones_pendientes_conductores_conductor_id",
                        column: x => x.conductor_id,
                        principalTable: "conductores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reportes_conductor",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    conductor_id = table.Column<int>(type: "integer", nullable: false),
                    viaje_id = table.Column<int>(type: "integer", nullable: true),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false),
                    tipo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    valor = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    fecha = table.Column<DateOnly>(type: "date", nullable: true),
                    nota = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    estado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    respuesta = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    atendido_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    atendido_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    creado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reportes_conductor", x => x.id);
                    table.CheckConstraint("ck_reportes_conductor_atendido_con_respuesta", "estado <> 'Atendido' OR (respuesta IS NOT NULL AND atendido_en IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_reportes_conductor_conductores_conductor_id",
                        column: x => x.conductor_id,
                        principalTable: "conductores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_reportes_conductor_usuarios_atendido_por_usuario_id",
                        column: x => x.atendido_por_usuario_id,
                        principalTable: "usuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_reportes_conductor_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "soportes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    viaje_id = table.Column<int>(type: "integer", nullable: false),
                    sp_item_id = table.Column<int>(type: "integer", nullable: false),
                    tipo = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    valor_conductor = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    categoria_conductor = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    nota = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    nombre_vendedor = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    documento_vendedor = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    celular_vendedor = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    capturado_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    recibido_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    valor_leido = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    nit_proveedor = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true),
                    dv_proveedor = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: true),
                    nombre_proveedor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    cufe = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    fuente_lectura = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    confianza_lectura = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: true),
                    valor_aceptado = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    motivo_rechazo = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    editado_despues_de_enviar = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    snapshot_original = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_soportes", x => x.id);
                    table.CheckConstraint("ck_soportes_aceptado_con_valor", "estado <> 'Aceptado' OR valor_aceptado IS NOT NULL");
                    table.CheckConstraint("ck_soportes_confianza_en_rango", "confianza_lectura IS NULL OR (confianza_lectura >= 0 AND confianza_lectura <= 1)");
                    table.CheckConstraint("ck_soportes_rechazado_con_motivo", "estado <> 'Rechazado' OR motivo_rechazo IS NOT NULL");
                    table.CheckConstraint("ck_soportes_valores_no_negativos", "valor_conductor >= 0 AND (valor_leido IS NULL OR valor_leido >= 0) AND (valor_aceptado IS NULL OR valor_aceptado >= 0)");
                    table.ForeignKey(
                        name: "FK_soportes_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sync_estado",
                columns: table => new
                {
                    lista = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    delta_link = table.Column<string>(type: "text", nullable: true),
                    ultima_ejecucion = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ultimo_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sync_estado", x => x.lista);
                });

            migrationBuilder.CreateTable(
                name: "soporte_archivos",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    soporte_id = table.Column<int>(type: "integer", nullable: true),
                    viaje_id = table.Column<int>(type: "integer", nullable: true),
                    nombre_archivo = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    content_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    tamano_bytes = table.Column<long>(type: "bigint", nullable: false),
                    sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ruta_almacen = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    recibido_en = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_soporte_archivos", x => x.id);
                    table.CheckConstraint("ck_soporte_archivos_sha256_formato", "sha256 ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_soporte_archivos_tamano_positivo", "tamano_bytes > 0");
                    table.CheckConstraint("ck_soporte_archivos_un_dueno", "num_nonnulls(soporte_id, viaje_id) = 1");
                    table.ForeignKey(
                        name: "FK_soporte_archivos_soportes_soporte_id",
                        column: x => x.soporte_id,
                        principalTable: "soportes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_soporte_archivos_viajes_viaje_id",
                        column: x => x.viaje_id,
                        principalTable: "viajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_perfiles_sharepoint_conductor_id",
                table: "perfiles_sharepoint",
                column: "conductor_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_perfiles_sharepoint_sp_item_id",
                table: "perfiles_sharepoint",
                column: "sp_item_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_publicaciones_pendientes_sin_publicar",
                table: "publicaciones_pendientes",
                column: "conductor_id",
                filter: "publicado_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_reportes_conductor_atendido_por_usuario_id",
                table: "reportes_conductor",
                column: "atendido_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_reportes_conductor_conductor_id",
                table: "reportes_conductor",
                column: "conductor_id");

            migrationBuilder.CreateIndex(
                name: "ix_reportes_conductor_pendientes",
                table: "reportes_conductor",
                column: "estado",
                filter: "estado = 'Pendiente'");

            migrationBuilder.CreateIndex(
                name: "IX_reportes_conductor_viaje_id",
                table: "reportes_conductor",
                column: "viaje_id");

            migrationBuilder.CreateIndex(
                name: "ux_reportes_conductor_sp_item_id",
                table: "reportes_conductor",
                column: "sp_item_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_soporte_archivos_sha256",
                table: "soporte_archivos",
                column: "sha256");

            migrationBuilder.CreateIndex(
                name: "ux_soporte_archivos_soporte_sha256",
                table: "soporte_archivos",
                columns: new[] { "soporte_id", "sha256" },
                unique: true,
                filter: "soporte_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_soporte_archivos_viaje_sha256",
                table: "soporte_archivos",
                columns: new[] { "viaje_id", "sha256" },
                unique: true,
                filter: "viaje_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_soportes_cufe",
                table: "soportes",
                column: "cufe",
                filter: "cufe IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_soportes_viaje_id",
                table: "soportes",
                column: "viaje_id");

            migrationBuilder.CreateIndex(
                name: "ux_soportes_sp_item_id",
                table: "soportes",
                column: "sp_item_id",
                unique: true);

            // soporte_archivos es de solo inserción, igual que movimientos_saldo: un archivo
            // recibido nunca se modifica ni se borra.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION soporte_archivos_solo_insercion() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'La tabla soporte_archivos es de solo inserción (operación % rechazada).', TG_OP;
END;
$$;

CREATE TRIGGER trg_soporte_archivos_sin_update_delete
    BEFORE UPDATE OR DELETE ON soporte_archivos
    FOR EACH ROW EXECUTE FUNCTION soporte_archivos_solo_insercion();

CREATE TRIGGER trg_soporte_archivos_sin_truncate
    BEFORE TRUNCATE ON soporte_archivos
    FOR EACH STATEMENT EXECUTE FUNCTION soporte_archivos_solo_insercion();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_soporte_archivos_sin_truncate ON soporte_archivos;
DROP TRIGGER IF EXISTS trg_soporte_archivos_sin_update_delete ON soporte_archivos;
DROP FUNCTION IF EXISTS soporte_archivos_solo_insercion();
");

            migrationBuilder.DropTable(
                name: "perfiles_sharepoint");

            migrationBuilder.DropTable(
                name: "publicaciones_pendientes");

            migrationBuilder.DropTable(
                name: "reportes_conductor");

            migrationBuilder.DropTable(
                name: "soporte_archivos");

            migrationBuilder.DropTable(
                name: "sync_estado");

            migrationBuilder.DropTable(
                name: "soportes");
        }
    }
}
