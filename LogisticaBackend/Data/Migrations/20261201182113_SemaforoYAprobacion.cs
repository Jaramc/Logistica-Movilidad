using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class SemaforoYAprobacion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "justificacion_aprobacion",
                table: "viajes",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "semaforo",
                table: "viajes",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Verde");

            migrationBuilder.CreateIndex(
                name: "ix_viajes_semaforo",
                table: "viajes",
                column: "semaforo");

            // Los viajes que ya tienen alertas reciben su semáforo con la regla de SemaforoViaje: las
            // Resuelta nunca cuentan.
            migrationBuilder.Sql(@"
UPDATE viajes v SET semaforo = CASE
    WHEN EXISTS (SELECT 1 FROM alertas_viaje a WHERE a.viaje_id = v.id AND a.nivel = 'Roja' AND a.estado IN ('Abierta', 'Aceptada', 'Rechazada')) THEN 'Rojo'
    WHEN EXISTS (SELECT 1 FROM alertas_viaje a WHERE a.viaje_id = v.id AND a.nivel = 'Amarilla' AND a.estado = 'Abierta') THEN 'Amarillo'
    ELSE 'Verde' END
WHERE EXISTS (SELECT 1 FROM alertas_viaje a WHERE a.viaje_id = v.id);
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_viajes_semaforo",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "justificacion_aprobacion",
                table: "viajes");

            migrationBuilder.DropColumn(
                name: "semaforo",
                table: "viajes");
        }
    }
}
