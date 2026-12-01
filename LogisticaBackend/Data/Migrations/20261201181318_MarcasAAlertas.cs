using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LogisticaBackend.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarcasAAlertas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Las marcas de la fase 2 pasan a alertas como historial, en estado Resuelta (no cuentan en
            // el semáforo). FotoRepetida y CufeRepetido → A04, FechaFueraDelViaje → A06, ValorDistinto →
            // A16 y LecturaFallida → A17. La clave lleva el id de la marca para no chocar con las claves
            // que el motor calcula ahora. La tabla soporte_marcas se elimina en la migración siguiente.
            migrationBuilder.Sql(@"
INSERT INTO alertas_viaje (viaje_id, soporte_id, codigo, clave, nivel, detalle, valores_hash, estado, creada_en, actualizada_en)
SELECT s.viaje_id,
       m.soporte_id,
       c.codigo,
       c.codigo || ':marca:' || m.id,
       c.nivel,
       left('Soporte #' || m.soporte_id || ': ' || m.detalle || ' (marca de la fase 2)', 500),
       encode(sha256(convert_to('marca|' || m.id || '|' || m.tipo || '|' || m.detalle, 'UTF8')), 'hex'),
       'Resuelta',
       m.creada_en,
       now()
FROM soporte_marcas m
JOIN soportes s ON s.id = m.soporte_id
JOIN (VALUES ('FotoRepetida', 'A04', 'Roja'),
             ('CufeRepetido', 'A04', 'Roja'),
             ('FechaFueraDelViaje', 'A06', 'Amarilla'),
             ('ValorDistinto', 'A16', 'Amarilla'),
             ('LecturaFallida', 'A17', 'Amarilla')) AS c(tipo, codigo, nivel) ON c.tipo = m.tipo
ON CONFLICT (viaje_id, clave) DO NOTHING;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM alertas_viaje WHERE clave LIKE '%:marca:%';");
        }
    }
}
