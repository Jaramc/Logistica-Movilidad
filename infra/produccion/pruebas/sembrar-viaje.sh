#!/usr/bin/env bash
# Siembra un viaje de PRUEBA en revisión, con dos soportes aceptados y sus fotos en el almacén, y lo
# aprueba por la API (login + 2FA a través de Caddy). La aprobación genera el expediente PDF dentro del
# contenedor de la API: así se prueba PDFsharp (fuentes incrustadas) y SkiaSharp (miniaturas) en Linux.
# Datos ficticios: conductor PRUEBA01, placa ZZZ999. Solo para el stack de levantar.sh.
#
#   infra/produccion/pruebas/sembrar-viaje.sh      → imprime el sha256 del expediente
set -euo pipefail
# shellcheck source=comun.sh
source "$(dirname "$0")/comun.sh"

VIAJE=1001
CODIGO=PRUEBA01
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

if [[ "$(psql_bd -c "SELECT count(*) FROM viajes WHERE id = $VIAJE")" != "0" ]]; then
  ok "el viaje $VIAJE ya existe"
  cliente expediente --viaje "$VIAJE" --salida "$PRUEBA_DIR/expediente-$VIAJE.pdf"
  exit 0
fi

paso "Fotos de los soportes (PNG generados aquí)"
python3 - "$TMP" <<'EOF'
import struct, sys, zlib
def png(ancho, alto, color):
    fila = b"\x00" + bytes(color) * ancho
    crudo = zlib.compress(fila * alto, 9)
    def bloque(tipo, datos):
        return struct.pack(">I", len(datos)) + tipo + datos + struct.pack(">I", zlib.crc32(tipo + datos) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + bloque(b"IHDR", struct.pack(">IIBBBBB", ancho, alto, 8, 2, 0, 0, 0))
            + bloque(b"IDAT", crudo) + bloque(b"IEND", b""))
open(sys.argv[1] + "/soporte1.png", "wb").write(png(320, 240, (200, 40, 40)))
open(sys.argv[1] + "/soporte2.png", "wb").write(png(240, 320, (40, 90, 200)))
EOF
mkdir -p "$TMP/almacen/$CODIGO/$VIAJE"
declare -A SHA TAM
for n in 1 2; do
  SHA[$n]="$(sha256sum "$TMP/soporte$n.png" | cut -d' ' -f1)"
  TAM[$n]="$(stat -c %s "$TMP/soporte$n.png")"
  cp "$TMP/soporte$n.png" "$TMP/almacen/$CODIGO/$VIAJE/${SHA[$n]}.png"
done
# Al volumen del almacén, con el dueño de la API (UID 1654), como los escribe AlmacenArchivosDisco.
tar -C "$TMP/almacen" -cf - . | docker run --rm -i --network none -v logistica_almacen:/datos --entrypoint sh postgres:16-alpine \
  -c 'tar -C /datos -xf - && chown -R 1654:1654 /datos'
ok "2 fotos en logistica_almacen/$CODIGO/$VIAJE"

paso "Viaje $VIAJE en revisión con dos soportes aceptados"
psql_bd <<EOF
BEGIN;
INSERT INTO conductores (id, codigo, nombre_completo, cedula) VALUES (1001, '$CODIGO', 'Conductor de Prueba', '1000000001');
INSERT INTO vehiculos (id, placa) VALUES (1001, 'ZZZ999');
INSERT INTO viajes (id, conductor_id, vehiculo_id, origen, destino, cliente, flete, fecha_inicio, fecha_fin, estado, modo_liquidacion)
VALUES ($VIAJE, 1001, 1001, 'Origen de prueba', 'Destino de prueba', 'Cliente de prueba', 500000,
        CURRENT_DATE - 3, CURRENT_DATE - 1, 'EnRevision', 'Soportes');
INSERT INTO soportes (id, viaje_id, sp_item_id, tipo, valor_conductor, recibido_en, estado, fuente_lectura, snapshot_original,
                      valor_aceptado, aceptado_en, nombre_vendedor, documento_vendedor, celular_vendedor)
VALUES (2001, $VIAJE, 1, 'ReciboInformal', 50000, now(), 'Aceptado', 'Ninguna', '{}', 50000, now(), 'Vendedor de prueba', '1000000002', '3000000000'),
       (2002, $VIAJE, 2, 'ReciboInformal', 30000, now(), 'Aceptado', 'Ninguna', '{}', 30000, now(), 'Vendedor de prueba', '1000000002', '3000000000');
-- Planilla revisada (Aprobado) y un traslado: sin ellos el viaje no se puede aprobar.
INSERT INTO planillas_viaje (id, viaje_id, fecha_inicial, fecha_final, placa, conductor, flete, anticipo, total_gastos, estado_revision)
VALUES (1001, $VIAJE, CURRENT_DATE - 3, CURRENT_DATE - 1, 'ZZZ999', 'Conductor de Prueba', 500000, 100000, 130000, 'Aprobado');
INSERT INTO traslados (id, viaje_id, fecha, valor, medio) VALUES (1001, $VIAJE, CURRENT_DATE - 3, 100000, 'Transferencia');
INSERT INTO soporte_archivos (id, soporte_id, nombre_archivo, content_type, tamano_bytes, sha256, ruta_almacen, recibido_en)
VALUES (3001, 2001, 'soporte1.png', 'image/png', ${TAM[1]}, '${SHA[1]}', '$CODIGO/$VIAJE/${SHA[1]}.png', now()),
       (3002, 2002, 'soporte2.png', 'image/png', ${TAM[2]}, '${SHA[2]}', '$CODIGO/$VIAJE/${SHA[2]}.png', now());
COMMIT;
EOF
ok "sembrado"

paso "Aprobar por la API (genera el expediente) y descargarlo"
cliente aprobar --viaje "$VIAJE"
cliente expediente --viaje "$VIAJE" --salida "$PRUEBA_DIR/expediente-$VIAJE.pdf"
