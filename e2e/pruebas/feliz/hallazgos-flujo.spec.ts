import type { ApiE2E } from '../../soporte/apiE2E';
import type { Conductor } from '../../soporte/conductor';
import { test, expect } from '../../soporte/fixtures';
import { viajeDeApp } from '../../soporte/escenarios';
import { ApiPanel, abrirDetalleViaje, fila, irA, llenarMonto, pestana } from '../../soporte/panel';

/**
 * Hallazgos encontrados al recorrer el flujo feliz (bloque 3). Cada prueba describe el
 * comportamiento esperado y está marcada con test.fail() mientras el hallazgo siga abierto
 * (docs/e2e-hallazgos.md). Cuando se corrija, se le quita el test.fail().
 */

// Base limpia en cada prueba: varias abren un viaje del conductor 1 con la misma placa.
test.use({ rol: 'administrador', semillaPorPrueba: true });

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

/** Un viaje de la app (modo Soportes) del conductor 1 con una factura leída, sin aceptar. */
async function viajeConFactura(conductor: Conductor, api: ApiE2E) {
  await conductor.crearPerfil();
  const viaje = await conductor.abrirViaje({ placa: 'EEA101' });
  await conductor.subirSoporte({ viaje, tipo: 'FacturaElectronica', valor: 120_000, categoria: 'ACPM', archivo: 'factura_qr_01.jpg' });
  await api.sincronizar();
}

test('H01 · al aceptar un soporte se puede corregir la categoría', async ({ page, api, conductor }) => {
  // H01: el backend acepta "categoria" en POST /api/soportes/{id}/aceptar (fase 3, bloque 1), pero
  // el diálogo del panel no tiene ese campo ni muestra la categoría que eligió el conductor.
  await viajeConFactura(conductor(1), api);
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await fila(page.getByRole('table'), 'Factura').getByRole('button', { name: 'Aceptar' }).click();
  const form = page.getByRole('form', { name: 'Aceptar soporte' });
  await expect(form).toBeVisible();
  test.fail(marcarHallazgo, 'H01: el diálogo de aceptar no permite corregir la categoría.');
  await expect(form.getByLabel(/Categoría/i)).toBeVisible({ timeout: 2_000 });
});

test('H02 · la pestaña Soportes no dice que el saldo sale de la planilla en un viaje en modo Soportes', async ({ page, api, conductor }) => {
  // H02: el texto quedó de la fase 2. En modo Soportes (fase 3) el saldo lo calcula la conciliación.
  await viajeConFactura(conductor(1), api);
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await expect(page.getByTestId('totales-soportes')).toBeVisible();
  test.fail(marcarHallazgo, 'H02: texto desactualizado en la pestaña Soportes.');
  await expect(page.getByText(/se sigue calculando con la planilla menos los traslados/)).toHaveCount(0, { timeout: 2_000 });
});

test('H03 · el filtro de Auditoría ofrece todas las acciones que se auditan', async ({ page }) => {
  // H03: la lista ACCIONES del frontend es la de la fase 1 (17); faltan SoporteAceptado, ViajeCerrado,
  // AlertaDecidida, PagoRegistrado, etc. (las 54 de AccionesAuditoria).
  await page.goto('/');
  await irA(page, 'Auditoría');
  const filtro = page.getByLabel('Acción');
  await expect(filtro.locator('option', { hasText: 'UsuarioCreado' })).toHaveCount(1);
  test.fail(marcarHallazgo, 'H03: el filtro de Auditoría solo tiene las acciones de la fase 1.');
  for (const accion of ['ConductorCreado', 'SoporteAceptado', 'AlertaDecidida', 'ViajeCerrado', 'PagoRegistrado']) {
    await expect(filtro.locator('option', { hasText: accion })).toHaveCount(1, { timeout: 2_000 });
  }
});

test('H04 · guardar una planilla cuya fecha final es anterior al inicio del viaje da 422 con las fechas', async ({ page, semilla, guardias }) => {
  // H04 (corregido): el viaje se cierra con la fecha final de la planilla revisada. Si no cabe en el
  // viaje, guardar la planilla responde 422 con un mensaje que nombra las fechas (antes, aprobar
  // respondía 500 por ck_viajes_fechas_en_orden).
  await page.goto('/');
  const panel = new ApiPanel(page, guardias);
  const conductor = semilla.conductores[1]!;
  const vehiculo = semilla.vehiculos[1]!;

  const r = await panel.enviar('POST', '/api/viajes', {
    conductorId: conductor.id, vehiculoId: vehiculo.id, origen: 'CALI', destino: 'PASTO', cliente: 'CLIENTE E2E',
    manifiesto: null, flete: 2_000_000, fechaInicio: '2026-11-01',
  });
  expect(r.status(), await r.text()).toBe(201);
  const viajeId = (await r.json()).id as number;
  const planilla = await panel.enviar('POST', '/api/planillas', {
    viajeId, origen: 'CALI', destino: 'PASTO', fechaInicial: '2026-06-13', fechaFinal: '2026-06-19', flete: 2_000_000, anticipo: 500_000,
    placa: vehiculo.placa, gastos: [{ concepto: 'PEAJES', valor: 50_000, etiqueta: 'PEAJES', categoria: 'PEAJES' }],
  });
  expect(planilla.status(), await planilla.text()).toBe(422);
  expect((await planilla.json()).detail).toBe(
    'La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026). Corrígela antes de guardar.',
  );
});

test('H04 · el borrador de la app con fechas imposibles se guarda, avisa y aprobar da 422, nunca 500', async ({ page, api, conductor, guardias }) => {
  // H04 (corregido): la planilla del fixture es de junio y el viaje de noviembre. El borrador se guarda
  // (para no perder la foto) y el detalle del viaje avisa qué fechas corregir.
  await page.goto('/');
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: 'EEA101', conPlanilla: true });

  const viaje = await (await panel.get(`/api/viajes/${viajeId}`)).json();
  expect(viaje.planillaPendiente).toBe(true);
  expect(viaje.avisosPlanilla).toEqual(
    expect.arrayContaining([expect.stringMatching(/^La fecha final de la planilla \(\d{2}\/06\/2026\) es anterior al inicio del viaje/)]),
  );
  expect((await panel.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 500_000, medio: 'Transferencia', nota: null })).status()).toBe(201);

  const aprobar = await panel.enviar('POST', `/api/viajes/${viajeId}/aprobar`);
  expect(aprobar.status(), await aprobar.text()).toBe(422);
});

test('H05 · el campo de dinero no pega lo escrito al valor anterior al entrar con Tab o con clic', async ({ page, api, conductor }) => {
  // H05 (corregido): al recibir el foco, MoneyInput selecciona todo en el mismo evento (antes, en un
  // setTimeout que perdía contra la primera tecla en un equipo lento). Lo escrito reemplaza el valor.
  await viajeConFactura(conductor(1), api);
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  const abrir = async () => {
    await fila(page.getByRole('table'), 'Factura').getByRole('button', { name: 'Aceptar' }).click();
    const form = page.getByRole('form', { name: 'Aceptar soporte' });
    await expect(form.getByLabel('Valor aceptado')).toHaveValue(/^\$\s120\.000$/);
    return form;
  };

  // Entrar con Tab y escribir enseguida.
  let form = await abrir();
  await form.getByRole('heading').click();
  await page.keyboard.press('Tab');
  await expect(form.getByLabel('Valor aceptado')).toBeFocused();
  await page.keyboard.type('100000');
  await form.getByLabel('Valor aceptado').blur();
  await expect(form.getByLabel('Valor aceptado')).toHaveValue(/^\$\s100\.000$/, { timeout: 2_000 });
  await form.getByRole('button', { name: 'Cancelar' }).click();

  // Clic y escribir.
  form = await abrir();
  await form.getByLabel('Valor aceptado').click();
  await page.keyboard.type('100000', { delay: 50 });
  await form.getByLabel('Valor aceptado').blur();
  await expect(form.getByLabel('Valor aceptado')).toHaveValue(/^\$\s100\.000$/, { timeout: 2_000 });
});

test('los montos muestran los puntos de miles mientras se escribe y a la API va el número limpio', async ({ page, api, conductor }) => {
  await viajeConFactura(conductor(1), api);
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await fila(page.getByRole('table'), 'Factura').getByRole('button', { name: 'Aceptar' }).click();
  const form = page.getByRole('form', { name: 'Aceptar soporte' });
  const campo = form.getByLabel('Valor aceptado');

  // Escribir: los puntos aparecen con cada dígito, sin esperar a salir del campo.
  await campo.click();
  await page.keyboard.type('159040');
  await expect(campo).toHaveValue('159.040');

  // Escribir en medio: el cursor sigue donde iba ("159|.040" → 2 → "1.592|.040").
  // (Home no mueve el cursor en macOS: se ubica como lo haría un clic en ese punto.)
  await campo.evaluate((el: HTMLInputElement) => el.setSelectionRange(3, 3));
  await page.keyboard.type('2');
  await expect(campo).toHaveValue('1.592.040');
  expect(await campo.evaluate((el: HTMLInputElement) => el.selectionStart)).toBe(5);

  // Borrar justo después de un punto ("1.|592.040") borra el dígito anterior.
  await campo.evaluate((el: HTMLInputElement) => el.setSelectionRange(2, 2));
  await page.keyboard.press('Backspace');
  await expect(campo).toHaveValue('592.040');

  // Pegar con puntos o sin ellos da lo mismo.
  const pegar = (texto: string) => campo.evaluate((el: HTMLInputElement, t) => {
    el.select();
    const datos = new DataTransfer();
    datos.setData('text/plain', t);
    el.dispatchEvent(new ClipboardEvent('paste', { clipboardData: datos, bubbles: true, cancelable: true }));
  }, texto);
  await pegar('1590402');
  await expect(campo).toHaveValue('1.590.402');
  await pegar('1.590.402');
  await expect(campo).toHaveValue('1.590.402');

  // Lo que se envía es el número, no el texto con puntos.
  const peticion = page.waitForRequest((r) => r.method() === 'POST' && /\/api\/soportes\/\d+\/aceptar$/.test(r.url()));
  await form.getByLabel(/Justificación/).fill('Valor de prueba del formato de montos.');
  await form.getByRole('button', { name: 'Confirmar aceptación' }).click();
  const cuerpo = (await peticion).postData() ?? '';
  expect(cuerpo).toContain('1590402');
  expect(cuerpo).not.toContain('1.590.402');
});

test('H06 · un traslado con un valor fuera de lo usual pide confirmación antes de guardarse', async ({ page, api, conductor, guardias }) => {
  // H06: los topes del servidor son amplios (20.000.000 por traslado, pago o soporte; ±100.000.000 en
  // saldo inicial y ajustes) y el panel no pide confirmación: un cero de más (18.700.000 en vez de
  // 1.870.000) se guarda sin aviso. Lo mismo en pagos y justificaciones; los ajustes no tienen pantalla.
  await conductor(1).crearPerfil();
  await conductor(1).abrirViaje({ placa: 'EEA101' });
  await api.sincronizar();
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');

  let posts = 0;
  page.on('request', (r) => { if (r.method() === 'POST' && r.url().includes('/traslados')) posts++; });
  guardias.esperarDialogo('confirm', /./, undefined, false); // si la confirmación es un confirm(), se acepta
  await page.getByRole('button', { name: 'Registrar traslado' }).click();
  await llenarMonto(page.getByLabel('Valor'), 18_700_000);
  await page.getByRole('button', { name: 'Guardar traslado' }).click();

  test.fail(marcarHallazgo, 'H06: se guarda sin confirmación.');
  // Esperado: antes de enviar, un confirm() o una confirmación en pantalla.
  await expect.poll(async () => guardias.aceptados.length > 0 || (await page.getByText(/confirm|¿seguro|fuera de lo usual/i).count()) > 0,
    { timeout: 3_000 }).toBe(true);
  expect(guardias.aceptados.length > 0 || posts === 0, 'no se envía sin confirmar').toBe(true);
});

test('H07 · la pestaña Soportes muestra sola lo que llega de SharePoint', async ({ page, api, conductor }) => {
  // H07: refetchOnWindowFocus está en false y no hay consulta periódica (solo el indicador de
  // sincronización, cada 60 s): lo que llega de la app no aparece hasta recargar.
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  await api.sincronizar();
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await expect(page.getByText('El conductor todavía no ha enviado soportes para este viaje.')).toBeVisible();

  await c.subirSoporte({ viaje, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
  await api.sincronizar();
  // Un refresco razonable: dentro del intervalo de sincronización (60 s); aquí se esperan 15 s.
  test.fail(marcarHallazgo, 'H07: hay que recargar para ver lo nuevo.');
  await expect(fila(page.getByRole('table'), /peaje/i)).toBeVisible({ timeout: 15_000 });
});
