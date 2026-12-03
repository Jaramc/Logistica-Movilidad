import type { Conductor } from '../../soporte/conductor';
import type { ApiE2E, ArchivoE2E } from '../../soporte/apiE2E';
import type { ClienteHttp } from '../../soporte/clienteHttp';
import { sesionApi } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';

/**
 * A05 (foto casi idéntica). @api: no usa navegador, corre una sola vez.
 * Los dos tiquetes de la misma caseta (caseta_01 y caseta_02) comparten formato y difieren en
 * número, valor y fecha.
 */

test.use({ semillaPorPrueba: true });

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

async function dosCasetas(conductor: Conductor, api: ApiE2E, lector: ClienteHttp) {
  await conductor.crearPerfil();
  const viaje = await conductor.abrirViaje({ placa: 'EEA101' });
  const subir = async (archivo: ArchivoE2E, valor: number) => {
    await conductor.subirSoporte({ viaje, tipo: 'TiquetePeaje', valor, categoria: 'PEAJES', archivo });
    await api.sincronizar();
  };
  await subir('caseta_01.jpg', 18_700);
  await subir('caseta_02.jpg', 23_900);
  const bandeja = await (await lector.get('/api/viajes?pagina=1&tamano=20&placa=EEA101')).json();
  const viajeId = bandeja.items[0].id as number;
  const soportes = (await (await lector.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes as {
    id: number; valorLeido: number | null; fechaFactura: string | null; estado: string;
  }[];
  const alertas = (await (await lector.get(`/api/viajes/${viajeId}/alertas`)).json()).alertas as { codigo: string; nivel: string; detalle: string }[];
  return { soportes, a05: alertas.filter((a) => a.codigo === 'A05') };
}

test('H15 · dos tiquetes de la misma caseta con distinto valor y fecha no dan A05 roja @api', async ({ api, conductor, guardias, usuario }) => {
  // H15: A05 solo compara las fotos reducidas a 9×8: dos tiquetes legítimos con el mismo formato quedan
  // a 6 bits o menos. Corrección propuesta: roja solo si las lecturas no se contradicen; si los dos
  // tienen valor y fecha leídos y difieren en alguno, sin alerta o amarilla.
  test.fail(marcarHallazgo, 'H15: A05 roja entre dos tiquetes distintos de la misma caseta.');
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const { soportes, a05 } = await dosCasetas(conductor(1), api, admin);
  await admin.cerrar();
  expect(a05.filter((a) => a.nivel === 'Roja').map((a) => a.detalle)).toEqual([]);
  expect(soportes).toHaveLength(2);
});

test('H15 · las lecturas de los dos tiquetes sí se contradicen @api', async ({ api, conductor, guardias, usuario }) => {
  // Precondición de H15 (debe pasar siempre): el sistema ya leyó valores y fechas distintos.
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const { soportes } = await dosCasetas(conductor(1), api, admin);
  await admin.cerrar();
  const orden = [...soportes].sort((a, b) => a.id - b.id);
  expect(orden.map((s) => s.valorLeido)).toEqual([18_700, 23_900]);
  expect(orden.map((s) => s.fechaFactura)).toEqual(['2026-11-02', '2026-11-04']);
});
