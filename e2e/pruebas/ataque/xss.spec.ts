import type { Page } from '@playwright/test';
import { aprobarViaje, sesionApi } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, fila, irA, pestana, type VistaPanel } from '../../soporte/panel';
import { leerPdf } from '../../soporte/pdf';

/**
 * Bloque 6: XSS guardado y reflejado. Todo lo que escribe un conductor o un usuario del panel se ve
 * como texto, en el panel y en el PDF. Un dialog del navegador hace fallar la prueba (guardias); además
 * se buscan los elementos que la carga habría creado, por si la CSP impide que corran.
 */

test.use({ rol: 'administrador', semillaPorPrueba: true });

// Cada carga termina con el nombre del campo: así se sabe cuál se vio.
const script = (c: string) => `<script>alert(1)</script>${c}`;
const img = (c: string) => `<img src=x onerror=alert(1)>${c}`;
const svg = (c: string) => `<svg/onload=alert(1)>${c}`;
const atributo = (c: string) => `"'><b autofocus onfocus=alert(1) x="${c}`;
const enlace = (c: string) => `javascript:alert(1)//${c}`;

async function sinInyeccion(pagina: Page, donde: string): Promise<void> {
  const inyectados = await pagina.evaluate(() =>
    [...document.querySelectorAll('img[src="x"], [onerror], [onload], [onfocus], [onclick], [onmouseover], b[autofocus], a[href^="javascript:" i], iframe, object, embed')]
      .concat([...document.querySelectorAll('script')].filter((s) => /alert/.test(s.textContent ?? '')))
      .map((e) => e.outerHTML.slice(0, 120)));
  expect(inyectados, `elementos inyectados en ${donde}`).toEqual([]);
}

test('XSS guardado en todos los campos de texto: el panel y el expediente lo muestran como texto', async ({ page, api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  const enviar = async (metodo: string, ruta: string, cuerpo: unknown) => {
    const r = await admin.enviar(metodo, ruta, cuerpo);
    expect(r.status(), `${metodo} ${ruta}: ${await r.text()}`).toBeLessThan(300);
    return r;
  };
  const json = async (ruta: string) => (await admin.get(ruta)).json();

  // Conductor, vehículo, usuario y cuenta.
  const c = conductor(1);
  await enviar('PUT', `/api/conductores/${c.datos.id}`, { nombreCompleto: img('NOMBRE-CONDUCTOR') });
  await enviar('POST', `/api/conductores/${c.datos.id}/saldo-inicial`, { valor: -1_000, fechaCorte: '2026-10-31', justificacion: script('JUST-SALDO') });
  await enviar('POST', '/api/vehiculos', { placa: 'XSS100', tipo: svg('TIPO') });
  await enviar('POST', '/api/usuarios', { email: 'xss@e2e.example', nombreCompleto: atributo('NOMBRE-USUARIO'), rol: 'Consulta' });

  // Lo que escribe el conductor en la app.
  await c.crearPerfil();
  const viajeItem = await c.abrirViaje({ placa: 'EEA101', origen: script('ORIGEN'), destino: img('DESTINO'), cliente: atributo('CLIENTE'), manifiesto: svg('MANIFIESTO') });
  const soporte = (valor: number, campo: string) => c.subirSoporte({
    viaje: viajeItem, tipo: 'ReciboInformal', valor, categoria: 'OTROS', archivo: campo === 'A' ? 'recibo_01.jpg' : 'desconocido_01.jpg',
    nombreArchivo: `${atributo(`ARCHIVO-${campo}`).replaceAll('"', '')}.jpg`,
    nota: img(`NOTA-${campo}`), nombreVendedor: script(`VENDEDOR-${campo}`), documentoVendedor: svg('DOC'),
    extra: { CelularVendedor: enlace('').slice(0, 20) },
  });
  await soporte(30_000, 'A');
  await soporte(40_000, 'B');
  await c.crearReporte({ Tipo: 'Otro', ViajeLookupId: viajeItem, Nota: img('NOTA-REPORTE') });
  await api.sincronizar();
  const viajeId = (await json('/api/viajes?placa=EEA101')).items[0].id as number;

  // Lo que escribe el panel sobre el viaje.
  await enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio: 'Efectivo', nota: img('NOTA-TRASLADO') });
  const rechazado = (await json(`/api/viajes/${viajeId}/soportes`)).soportes.find((s: { valorConductor: number }) => s.valorConductor === 40_000);
  await enviar('POST', `/api/soportes/${rechazado.id}/rechazar`, { motivo: atributo('MOTIVO-RECHAZO'), version: rechazado.version });
  const reportes = await json('/api/reportes-conductores');
  const reporte = (reportes.items ?? reportes)[0];
  await enviar('POST', `/api/reportes-conductores/${reporte.id}/responder`, { respuesta: script('RESPUESTA'), version: reporte.version });
  await c.enviarARevision(viajeItem);
  await api.sincronizar();
  await enviar('POST', '/api/Planillas', {
    viajeId, origen: script('P-ORIGEN'), destino: img('P-DESTINO'), fechaInicial: '2026-11-01', fechaFinal: '2026-11-05', flete: 3_000_000, anticipo: 0, placa: 'EEA101',
    manifiesto: svg('P-MANIF'), empresaTransportadora: atributo('P-EMPRESA'),
    gastos: [
      { concepto: 'PARQUEO', valor: 20_000, etiqueta: 'PARQUEO', descripcion: img('P-DESCRIPCION'), categoria: 'PARQUEO' },
      { concepto: script('P-CONCEPTO'), valor: 10_000, etiqueta: null, descripcion: script('P-CONCEPTO'), categoria: 'OTROS' },
    ],
  });
  await enviar('POST', `/api/viajes/${viajeId}/justificaciones`, { categoria: 'PARQUEO', valor: 10_000, texto: img('JUSTIFICACION') });

  // Recorre cada vista y anota el texto visible y los valores de los campos.
  let visto = '';
  const anotar = async (donde: string) => {
    await sinInyeccion(page, donde);
    visto += (await page.locator('body').innerText()) + '\n' + (await page.locator('input, textarea').evaluateAll((e) => e.map((x) => (x as HTMLInputElement).value).join('\n'))) + '\n';
  };
  const recorrerDetalle = async () => {
    await abrirDetalleViaje(page, 'EEA101');
    await expect(page.getByRole('heading', { name: 'Traslados' })).toBeVisible();
    await anotar('detalle: Resumen');
    await pestana(page, 'Soportes');
    await expect(page.getByTestId('totales-soportes')).toBeVisible();
    await anotar('detalle: Soportes');
    await pestana(page, 'Conciliación');
    await expect(page.getByRole('row', { name: 'Categoría PARQUEO' })).toBeVisible();
    await anotar('detalle: Conciliación');
    await pestana(page, 'Alertas');
    await expect(page.getByText(/alertas? abiertas? por decidir\.|Sin alertas abiertas\./)).toBeVisible();
    await anotar('detalle: Alertas');
  };
  await page.goto('/');
  await recorrerDetalle();
  for (const s of (await json(`/api/viajes/${viajeId}/soportes`)).soportes.filter((x: { estado: string }) => x.estado === 'Leido')) {
    await enviar('POST', `/api/soportes/${s.id}/aceptar`, { valorAceptado: s.valorConductor, justificacion: script('JUST-SOPORTE'), version: s.version });
  }
  for (const a of (await json(`/api/viajes/${viajeId}/alertas`)).alertas.filter((x: { estado: string }) => x.estado === 'Abierta')) {
    await enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision: 'Aceptar', comentario: img('COMENTARIO'), version: a.version });
  }
  await aprobarViaje(admin, viajeId);
  await page.reload();
  await recorrerDetalle();

  // Un texto de cada vista que confirma que ya cargó.
  const vistas: [VistaPanel, string][] = [
    ['Conductores', 'CONDUCTOR DOS E2E'], ['Vehículos', 'XSS100'], ['Historial', 'P-ORIGEN'], ['Reportes', script('RESPUESTA')],
    ['Usuarios', 'xss@e2e.example'], ['Elementos detenidos', 'detenid'], ['Auditoría', 'ConductorActualizado'], ['Viajes', 'EEA101'],
  ];
  for (const [vista, cargada] of vistas) {
    await irA(page, vista);
    if (vista === 'Reportes') await page.getByLabel('Mostrar').selectOption('Todos');
    await expect(page.locator('main').getByText(cargada).first(), vista).toBeVisible();
    await anotar(vista);
    if (vista === 'Conductores') {
      await fila(page, img('NOMBRE-CONDUCTOR')).getByRole('button', { name: 'Movimientos' }).click();
      await expect(page.getByText('JUST-SALDO')).toBeVisible();
      await anotar('Movimientos');
    }
  }

  // El manifiesto, la nota y el vendedor del soporte no se muestran en el panel (H23).
  const esperadosEnPanel = [
    img('NOMBRE-CONDUCTOR'), svg('TIPO'), atributo('NOMBRE-USUARIO'), script('ORIGEN'), img('DESTINO'), atributo('CLIENTE'), script('JUST-SALDO'), script('RESPUESTA'),
    img('NOTA-REPORTE'), img('NOTA-TRASLADO'), atributo('MOTIVO-RECHAZO'), img('JUSTIFICACION'), img('COMENTARIO'), script('P-ORIGEN'), img('P-DESTINO'),
  ];
  // innerText respeta text-transform: se compara sin mayúsculas.
  const enMinusculas = visto.toLowerCase();
  expect(esperadosEnPanel.filter((t) => !enMinusculas.includes(t.toLowerCase())), 'cargas que no se ven completas como texto en el panel').toEqual([]);

  // El expediente: el JSON guarda el texto tal cual y el PDF lo dibuja, sin acciones ni enlaces.
  const pdf = await admin.get(`/api/viajes/${viajeId}/expediente.pdf`);
  expect(pdf.status()).toBe(200);
  const { texto, objetos } = leerPdf(await pdf.body());
  const sinEspacios = texto.replace(/\s/g, ''); // el PDF parte las líneas donde caben
  const esperadosEnPdf = [img('NOMBRE-CONDUCTOR'), script('ORIGEN'), img('DESTINO'), atributo('CLIENTE'), svg('MANIFIESTO'), img('JUSTIFICACION'), img('COMENTARIO')];
  expect(esperadosEnPdf.filter((t) => !sinEspacios.includes(t.replace(/\s/g, ''))), 'cargas que no están como texto en el PDF').toEqual([]);
  expect(objetos.match(/\/(JavaScript|JS|Launch|OpenAction|AA|URI|EmbeddedFile|SubmitForm)\b/g) ?? []).toEqual([]);
  const expediente = await admin.get(`/api/viajes/${viajeId}/expediente.json`);
  expect((await expediente.json()).viaje.cliente).toBe(atributo('CLIENTE'));
  await admin.cerrar();
});

test('XSS escrito en los formularios: los mensajes de error y lo guardado se ven como texto', async ({ page }) => {
  await page.goto('/');
  await irA(page, 'Conductores');
  await page.getByLabel('Nombre completo').fill(img('FORM-CONDUCTOR'));
  await page.getByLabel('Cédula').fill('900800700');
  await page.getByRole('button', { name: 'Crear conductor' }).click();
  await expect(fila(page, img('FORM-CONDUCTOR'))).toBeVisible();
  // El confirm cita el nombre: es texto del navegador, no HTML.
  await sinInyeccion(page, 'Conductores');

  await irA(page, 'Vehículos');
  await page.getByLabel('Placa').fill('<img src=x onerror=alert(1)>');
  await page.getByRole('button', { name: 'Crear vehículo' }).click();
  await expect(page.locator('main')).toContainText(/placa/i);
  await sinInyeccion(page, 'Vehículos');

  await irA(page, 'Usuarios');
  await page.getByLabel('Correo').fill('form-xss@e2e.example');
  await page.getByLabel('Nombre completo').fill(script('FORM-USUARIO'));
  await page.getByRole('button', { name: /Crear usuario/ }).click();
  await expect(fila(page, script('FORM-USUARIO'))).toBeVisible();
  await sinInyeccion(page, 'Usuarios');

  await irA(page, 'Viajes');
  await page.getByLabel('Filtrar por placa').fill('"><img src=x onerror=alert(1)>');
  await page.waitForLoadState('networkidle');
  await sinInyeccion(page, 'filtro de Viajes');
});
