import type { Page } from '@playwright/test';
import { consultar } from '../../soporte/bloqueos';
import { aprobarViaje, prepararViajeDeApp, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, ApiPanel, llenarMonto, pestana } from '../../soporte/panel';

/**
 * Bloque 9: reglas de negocio por la interfaz. En cada caso: la pantalla explica por qué no se puede, la
 * API responde el código esperado y la cuenta del conductor no se mueve.
 */

test.use({ rol: 'administrador', semillaPorPrueba: true });

const PLACA = 'EEA101';
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;
const hallazgo = (motivo: string) => test.fail(marcarHallazgo, motivo);

type Alerta = { id: number; codigo: string; estado: string; version: number; detalle: string };
const alertas = async (panel: ApiPanel, viajeId: number) => (await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas as Alerta[];
const a13 = async (panel: ApiPanel, viajeId: number) => (await alertas(panel, viajeId)).filter((a) => a.codigo === 'A13').map((a) => a.estado);

/** Estado del viaje, saldo y movimientos del conductor: lo que un intento rechazado no puede cambiar. */
async function cuenta(panel: ApiPanel, viajeId: number) {
  const viaje = await panel.json(`/api/viajes/${viajeId}`);
  const movimientos = (await panel.json(`/api/conductores/${viaje.conductorId}/movimientos?pagina=1&tamano=50`)).items as { id: number }[];
  return { estado: viaje.estado, saldoViaje: viaje.saldoViaje, saldo: (await panel.json(`/api/conductores/${viaje.conductorId}`)).saldo, movimientos: movimientos.map((m) => m.id) };
}

/** Lo que responde la API a un intento que debe rechazar: código y, si trae, el texto del detalle. */
async function rechazada(panel: ApiPanel, ruta: string, cuerpo: unknown, codigo: number, texto?: RegExp): Promise<void> {
  const r = await panel.enviar('POST', ruta, cuerpo);
  expect(r.status(), `${ruta}: ${await r.text()}`).toBe(codigo);
  if (texto) expect(await r.text()).toMatch(texto);
}

const aviso = (p: Page, texto: string | RegExp) => p.getByRole('alert').filter({ hasText: texto });

test('aprobar con alertas abiertas: se explica cuántas faltan; una pantalla vieja muestra el motivo', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await page.getByRole('button', { name: 'Aprobar en rojo…' }).click();
  const region = page.getByRole('region', { name: 'Aprobar en rojo' });
  await region.getByLabel('Justificación').fill('Prueba');

  // Con la pantalla abierta, una alerta decidida se reabre (en la base, para no cambiar nada más).
  consultar(`UPDATE alertas_viaje SET estado = 'Abierta' WHERE id = (SELECT min(id) FROM alertas_viaje WHERE viaje_id = ${viajeId} AND estado = 'Aceptada')`);
  const antes = await cuenta(panel, viajeId);
  await region.getByRole('button', { name: 'Aprobar en rojo' }).click();
  await expect(aviso(page, 'El viaje tiene alertas abiertas')).toBeVisible();

  await page.reload();
  await abrirDetalleViaje(page, PLACA);
  await expect(page.getByText('Falta 1 alerta por decidir antes de aprobar.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Aprobar viaje' })).toBeDisabled();
  await rechazada(panel, `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' }, 422, /alertasAbiertas/);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

test('aprobar en rojo: el revisor no puede y el administrador debe justificar', async ({ page, abrirSesion, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  const antes = await cuenta(panel, viajeId);
  const revisor = await abrirSesion('revisor');
  await revisor.goto('/');
  await abrirDetalleViaje(revisor, PLACA);
  await expect(revisor.getByText('El viaje está en rojo: solo un Administrador puede aprobarlo.')).toBeVisible();
  await expect(revisor.getByRole('button', { name: 'Aprobar viaje' })).toBeDisabled();
  await rechazada(new ApiPanel(revisor, guardias), `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' }, 403);

  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await page.getByRole('button', { name: 'Aprobar en rojo…' }).click();
  const region = page.getByRole('region', { name: 'Aprobar en rojo' });
  await expect(region.getByText(/Para aprobarlo, deja la justificación/)).toBeVisible();
  await expect(region.getByRole('button', { name: 'Aprobar en rojo' })).toBeDisabled();
  await region.getByLabel('Justificación').fill('   ');
  await expect(region.getByRole('button', { name: 'Aprobar en rojo' })).toBeDisabled();
  for (const cuerpo of [{}, { justificacion: null }, { justificacion: '   ' }]) await rechazada(panel, `/api/viajes/${viajeId}/aprobar`, cuerpo, 422, /justificaci/i);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

test('justificar más de la diferencia', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  const antes = await cuenta(panel, viajeId);
  const conciliacion = () => panel.json(`/api/viajes/${viajeId}/conciliacion`);
  const x = ((await conciliacion()).categorias as { categoria: string; porJustificar: number }[]).find((c) => c.porJustificar > 0)!;
  const previa = await conciliacion();
  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Conciliación');
  await page.getByRole('row', { name: `Categoría ${x.categoria}` }).getByRole('button', { name: 'Justificar sin soporte' }).click();
  const region = page.getByRole('region', { name: `Justificar ${x.categoria}` });
  await llenarMonto(region.getByLabel('Valor'), x.porJustificar + 1);
  await region.getByLabel('Justificación').fill('De más');
  await expect(region.getByText(/El valor no puede pasar de/)).toBeVisible();
  await expect(region.getByRole('button', { name: 'Guardar justificación' })).toBeDisabled();
  for (const valor of [x.porJustificar + 1, x.porJustificar + 0.01]) {
    await rechazada(panel, `/api/viajes/${viajeId}/justificaciones`, { categoria: x.categoria, valor, texto: 'x' }, 422, /mayor que la diferencia/i);
  }
  expect(await conciliacion()).toEqual(previa);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

test('viaje aprobado: no se justifica, no se tocan los soportes ni los traslados, y una pantalla vieja lo explica', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  const x = ((await panel.json(`/api/viajes/${viajeId}/conciliacion`)).categorias as { categoria: string; porJustificar: number }[]).find((c) => c.porJustificar > 0)!;
  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Conciliación');
  await page.getByRole('row', { name: `Categoría ${x.categoria}` }).getByRole('button', { name: 'Justificar sin soporte' }).click();
  const region = page.getByRole('region', { name: `Justificar ${x.categoria}` });
  await region.getByLabel('Justificación').fill('Tarde');
  await aprobarViaje(panel, viajeId);
  const antes = await cuenta(panel, viajeId);
  await region.getByRole('button', { name: 'Guardar justificación' }).click();
  await expect(aviso(page, 'El viaje ya fue aprobado; reábrelo para cambiar las justificaciones.')).toBeVisible();

  await page.reload();
  await abrirDetalleViaje(page, PLACA);
  await expect(page.getByRole('button', { name: /^Aprobar/ })).toHaveCount(0);
  await pestana(page, 'Conciliación');
  await expect(page.getByRole('row', { name: `Categoría ${x.categoria}` })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Justificar sin soporte' })).toHaveCount(0);
  await pestana(page, 'Soportes');
  await expect(page.getByTestId(/^soporte-/)).toHaveCount(1);
  await expect(page.getByRole('button', { name: /^(Aceptar|Rechazar)$/ })).toHaveCount(0);

  const [s] = (await panel.json(`/api/viajes/${viajeId}/soportes`)).soportes;
  await rechazada(panel, `/api/viajes/${viajeId}/justificaciones`, { categoria: x.categoria, valor: 1, texto: 'x' }, 409);
  await rechazada(panel, `/api/soportes/${s.id}/rechazar`, { motivo: 'x', version: s.version }, 409);
  await rechazada(panel, `/api/soportes/${s.id}/aceptar`, { valorAceptado: 1, justificacion: 'x', version: s.version }, 409);
  await rechazada(panel, `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1, medio: 'Giro' }, 409);
  await rechazada(panel, `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' }, 409);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

for (const ligado of [true, false]) {
  test(`reabrir con un pago posterior ${ligado ? 'del viaje' : 'sin viaje'}: no se puede y se explica`, async ({ page, guardias, api, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    const c = conductor(1);
    const { viajeId } = await viajeDeApp(c, api, panel, { placa: PLACA, conPlanilla: true });
    await prepararViajeDeApp(panel, viajeId, 'Aceptar');
    await aprobarViaje(panel, viajeId);
    const pago = await panel.enviar('POST', `/api/conductores/${c.datos.id}/pagos`, { viajeId: ligado ? viajeId : null, tipo: 'PagoEmpresa', valor: 1_000, fecha: '2026-11-10' });
    expect(pago.status()).toBe(201);
    const antes = await cuenta(panel, viajeId);
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    guardias.esperarDialogo('prompt', /Motivo de la reapertura/, 'Prueba');
    await page.getByRole('button', { name: 'Reabrir viaje' }).click();
    const motivo = ligado ? 'El viaje ya tiene pagos registrados; no se puede reabrir.' : 'Hay pagos registrados después de la aprobación de este viaje';
    await expect(aviso(page, motivo)).toBeVisible();
    await rechazada(panel, `/api/viajes/${viajeId}/reabrir`, { motivo: 'x' }, 409);
    expect(await cuenta(panel, viajeId)).toEqual(antes);
  });
}

test('un soporte que todavía se lee no se acepta; rechazar exige motivo', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  const antes = await cuenta(panel, viajeId);
  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Soportes');
  await page.getByRole('button', { name: 'Rechazar', exact: true }).click();
  const rechazo = page.getByRole('form', { name: 'Rechazar soporte' });
  await expect(rechazo.getByRole('button', { name: 'Confirmar rechazo' })).toBeDisabled();
  await rechazo.getByLabel(/Motivo del rechazo/).fill('   ');
  await expect(rechazo.getByRole('button', { name: 'Confirmar rechazo' })).toBeDisabled();
  let [s] = (await panel.json(`/api/viajes/${viajeId}/soportes`)).soportes;
  for (const motivo of ['', '   ']) await rechazada(panel, `/api/soportes/${s.id}/rechazar`, { motivo, version: s.version }, 422, /motivo/i);

  // Con la pantalla abierta, el soporte vuelve a estar en lectura.
  await rechazo.getByLabel(/Motivo del rechazo/).fill('Foto ilegible');
  consultar(`UPDATE soportes SET estado = 'Recibido' WHERE id = ${s.id}`);
  await rechazo.getByRole('button', { name: 'Confirmar rechazo' }).click();
  await expect(aviso(page, 'El soporte todavía se está leyendo.')).toBeVisible();
  await page.reload();
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Soportes');
  await expect(page.getByTestId(`soporte-${s.id}`)).toContainText('Recibido');
  await expect(page.getByRole('button', { name: /^(Aceptar|Rechazar)$/ })).toHaveCount(0);
  [s] = (await panel.json(`/api/viajes/${viajeId}/soportes`)).soportes;
  await rechazada(panel, `/api/soportes/${s.id}/aceptar`, { valorAceptado: null, justificacion: null, version: s.version }, 409, /todavía se está leyendo/);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

test('aprobar con la planilla sin revisar', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  expect((await panel.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio: 'Giro' })).status()).toBe(201);
  for (const a of (await alertas(panel, viajeId)).filter((y) => y.estado === 'Abierta')) {
    expect((await panel.enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision: 'Aceptar', comentario: 'x', version: a.version })).status()).toBe(200);
  }
  const antes = await cuenta(panel, viajeId);
  await page.goto('/');
  await abrirDetalleViaje(page, PLACA);
  await expect(page.getByText(/nadie la ha revisado. Ábrela, corrige lo que haga falta y guárdala antes de aprobar/)).toBeVisible();
  await page.getByRole('button', { name: 'Aprobar en rojo…' }).click();
  const region = page.getByRole('region', { name: 'Aprobar en rojo' });
  await region.getByLabel('Justificación').fill('Prueba');
  await region.getByRole('button', { name: 'Aprobar en rojo' }).click();
  await expect(aviso(page, 'La planilla del viaje no ha sido revisada.')).toBeVisible();
  await rechazada(panel, `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' }, 422, /no ha sido revisada/);
  expect(await cuenta(panel, viajeId)).toEqual(antes);
});

test('A13: aparece a los 31 días; un pago parcial no la quita y el pago total sí', async ({ page, abrirSesion, olvidarSesiones, guardias, api, conductor }) => {
  const previo = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, previo, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(previo, viajeId, 'Aceptar');
  await aprobarViaje(previo, viajeId);
  const { pendiente } = await previo.json(`/api/viajes/${viajeId}`);
  expect(pendiente).toBeGreaterThan(1_000);

  const adelantar = async (dias: string) => {
    await api.avanzarReloj(dias);
    await api.tareaDiaria();
    olvidarSesiones();
    const p = await abrirSesion('administrador');
    await p.goto('/');
    return p;
  };
  // El día 30 todavía está dentro del plazo.
  expect(await a13(new ApiPanel(await adelantar('30.00:00:00'), guardias), viajeId)).toEqual([]);
  const p = await adelantar('1.00:00:00');
  const panel = new ApiPanel(p, guardias);
  expect(await a13(panel, viajeId)).toEqual(['Abierta']);
  await abrirDetalleViaje(p, PLACA);
  await pestana(p, 'Alertas');
  const tarjeta = p.getByRole('listitem', { name: 'Alerta A13' });
  await expect(tarjeta).toContainText(/pendiente desde hace más de 30 días/);

  const pagar = async (valor: number) => {
    await pestana(p, 'Resumen');
    await p.getByRole('button', { name: 'Registrar pago o descuento' }).click();
    await p.getByLabel('Tipo').selectOption('PagoEmpresa');
    await llenarMonto(p.getByLabel('Valor'), valor);
    await p.getByRole('button', { name: 'Guardar', exact: true }).click();
    await expect(p.getByRole('heading', { name: 'Registrar pago o descuento' })).toBeHidden();
  };
  await pagar(1_000);
  expect(await a13(panel, viajeId)).toEqual(['Abierta']);
  expect((await panel.json(`/api/viajes/${viajeId}`)).estado).toBe('Aprobado');
  await pagar(pendiente - 1_000);
  expect(await a13(panel, viajeId)).toEqual(['Resuelta']);
  expect((await panel.json(`/api/viajes/${viajeId}`)).estado).toBe('Saldado');
  await p.reload();
  await abrirDetalleViaje(p, PLACA);
  await pestana(p, 'Alertas');
  await expect(tarjeta).toContainText('Resuelta');
});

// ------------------------------------------------------------------ hallazgos

test('H40 · A13 se resuelve si el pago total no se ligó al viaje', async ({ page, abrirSesion, olvidarSesiones, guardias, api, conductor }) => {
  const previo = new ApiPanel(page, guardias);
  const c = conductor(1);
  const { viajeId } = await viajeDeApp(c, api, previo, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(previo, viajeId, 'Aceptar');
  await aprobarViaje(previo, viajeId);
  const { pendiente } = await previo.json(`/api/viajes/${viajeId}`);
  await api.avanzarReloj('31.00:00:00');
  await api.tareaDiaria();
  olvidarSesiones();
  const p = await abrirSesion('administrador');
  await p.goto('/');
  const panel = new ApiPanel(p, guardias);
  if ((await a13(panel, viajeId))[0] !== 'Abierta') throw new Error('No apareció A13.');
  if (!(await panel.enviar('POST', `/api/conductores/${c.datos.id}/pagos`, { viajeId: null, tipo: 'PagoEmpresa', valor: pendiente, fecha: '2026-12-02' })).ok()) throw new Error('No se registró el pago.');
  await api.tareaDiaria();
  if ((await panel.json(`/api/viajes/${viajeId}`)).estado !== 'Saldado') throw new Error('El viaje no quedó saldado.');
  hallazgo('H40: al quedar Saldado, el viaje solo se reevalúa si el pago es suyo; la tarea diaria tampoco lo mira.');
  expect(await a13(panel, viajeId)).toEqual(['Resuelta']);
});

test('H41 · un viaje recién aprobado no tiene A13 con el reloj de la app adelantado', async ({ abrirSesion, olvidarSesiones, guardias, api, conductor }) => {
  await api.avanzarReloj('60.00:00:00');
  olvidarSesiones();
  const p = await abrirSesion('administrador');
  await p.goto('/');
  const panel = new ApiPanel(p, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  await aprobarViaje(panel, viajeId);
  await api.tareaDiaria();
  hallazgo('H41: CreadoEn del movimiento usa la hora real, no el reloj de la app, y A13 cuenta los días desde ahí.');
  expect(await a13(panel, viajeId)).toEqual([]);
});

test('H42 · la pantalla explica por qué un soporte en lectura no tiene botones', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA, conPlanilla: true });
  await page.goto('/');
  consultar(`UPDATE soportes SET estado = 'Recibido' WHERE viaje_id = ${viajeId}`);
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Soportes');
  await expect(page.getByTestId(/^soporte-/)).toContainText('Recibido');
  hallazgo('H42: sin botones y sin texto que diga que todavía se está leyendo.');
  await expect(page.locator('body')).toContainText(/leyendo/i, { timeout: 2_000 });
});
