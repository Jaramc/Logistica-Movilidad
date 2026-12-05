import type { Locator, Page } from '@playwright/test';
import type { ApiE2E } from '../../soporte/apiE2E';
import { consultar, esperarDetenidas, retener } from '../../soporte/bloqueos';
import type { Conductor } from '../../soporte/conductor';
import { aprobarViaje, prepararViajeDeApp, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, ApiPanel, llenarMonto, pestana } from '../../soporte/panel';

/** Bloque 8, con navegador: dos administradores en dos contextos a la vez y doble clic en lo que crea algo. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

const PLACA = 'EEA101';

async function enRevision(page: Page, panel: ApiPanel, api: ApiE2E, c: Conductor, preparado: boolean): Promise<number> {
  const { viajeId } = await viajeDeApp(c, api, panel, { placa: PLACA, conPlanilla: true });
  if (preparado) await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  await page.goto('/');
  return viajeId;
}

async function abrirAprobacionEnRojo(p: Page): Promise<Locator> {
  await abrirDetalleViaje(p, PLACA);
  await p.getByRole('button', { name: 'Aprobar en rojo…' }).click();
  const region = p.getByRole('region', { name: 'Aprobar en rojo' });
  await region.getByLabel('Justificación').fill('Aprobado en la prueba');
  return region.getByRole('button', { name: 'Aprobar en rojo' });
}

/** El doble clic de una persona: dos clics completos con 60 ms entre uno y otro, aunque el botón ya esté deshabilitado. */
async function dobleClic(boton: Locator): Promise<void> {
  await expect(boton).toBeEnabled();
  await boton.scrollIntoViewIfNeeded();
  const caja = (await boton.boundingBox())!;
  const raton = boton.page().mouse;
  await raton.move(caja.x + caja.width / 2, caja.y + caja.height / 2);
  for (let i = 0; i < 2; i++) {
    await raton.down();
    await raton.up();
    if (i === 0) await boton.page().waitForTimeout(60);
  }
}

test('dos personas aprueban el mismo viaje: una lo logra, la otra ve el aviso y hay un solo cierre', async ({ page, abrirSesion, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const c = conductor(1);
  const viajeId = await enRevision(page, panel, api, c, true);
  const otra = await abrirSesion('administrador', 1);
  await otra.goto('/');
  const botones = [await abrirAprobacionEnRojo(page), await abrirAprobacionEnRojo(otra)];
  const soltar = await retener(`SELECT 1 FROM conductores WHERE id = ${c.datos.id} FOR UPDATE`);
  try {
    for (const b of botones) await b.click();
    await esperarDetenidas(2);
  } finally {
    await soltar();
  }
  // Orden único (docs/bloqueos.md): la segunda espera al conductor y revisa el estado después; ve el viaje aprobado.
  const aviso = (p: Page) => p.getByText('El viaje ya fue aprobado.');
  await expect.poll(async () => (await aviso(page).count() > 0 ? 1 : 0) + (await aviso(otra).count() > 0 ? 1 : 0)).toBe(1);
  const movimientos = (await panel.json(`/api/conductores/${c.datos.id}/movimientos?pagina=1&tamano=50`)).items as { tipo: string }[];
  expect(movimientos.filter((m) => m.tipo === 'CierreViaje')).toHaveLength(1);
  // El expediente se genera después de confirmar el cierre: el aviso de la otra persona puede llegar antes.
  await expect.poll(async () => {
    const viaje = await panel.json(`/api/viajes/${viajeId}`);
    return [viaje.estado, viaje.expedientes];
  }).toEqual(['Aprobado', 1]);
});

test('dos personas deciden la misma alerta: la segunda ve el aviso y la decisión de la primera queda', async ({ page, abrirSesion, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const viajeId = await enRevision(page, panel, api, conductor(1), false);
  const otra = await abrirSesion('administrador', 1);
  await otra.goto('/');
  const botones: Locator[] = [];
  for (const [p, accion] of [[page, 'Aceptar'], [otra, 'Rechazar']] as const) {
    await abrirDetalleViaje(p, PLACA);
    await pestana(p, 'Alertas');
    const tarjeta = p.getByRole('listitem', { name: /^Alerta A/ }).first();
    await tarjeta.getByRole('button', { name: accion }).click();
    await tarjeta.getByLabel('Comentario').fill(`Decisión: ${accion}`);
    botones.push(tarjeta.getByRole('button', { name: `Confirmar: ${accion.toLowerCase()}` }));
  }
  await botones[0]!.click();
  await expect.poll(async () => consultar(`SELECT count(*) FROM alertas_viaje WHERE viaje_id = ${viajeId} AND estado = 'Aceptada'`)).toBe('1');
  await botones[1]!.click();
  await expect(otra.getByText(/modificad[oa] por otra persona/).first()).toBeVisible();
  expect(consultar(`SELECT string_agg(comentario, ',') FROM alertas_viaje WHERE viaje_id = ${viajeId} AND comentario IS NOT NULL`)).toBe('Decisión: Aceptar');
});

test('doble clic en Guardar traslado: un solo traslado', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const viajeId = await enRevision(page, panel, api, conductor(1), false);
  await abrirDetalleViaje(page, PLACA);
  await page.getByRole('button', { name: 'Registrar traslado' }).click();
  await llenarMonto(page.getByLabel('Valor'), 70_000);
  await dobleClic(page.getByRole('button', { name: 'Guardar traslado' }));
  await page.waitForTimeout(1_500);
  expect((await panel.json(`/api/viajes/${viajeId}`)).traslados).toHaveLength(1);
});

test('doble clic en Guardar justificación: una sola justificación', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const viajeId = await enRevision(page, panel, api, conductor(1), false);
  const { categorias } = await panel.json(`/api/viajes/${viajeId}/conciliacion`);
  const x = (categorias as { categoria: string; porJustificar: number }[]).find((y) => y.porJustificar > 10_000)!;
  await abrirDetalleViaje(page, PLACA);
  await pestana(page, 'Conciliación');
  await page.getByRole('row', { name: `Categoría ${x.categoria}` }).getByRole('button', { name: 'Justificar sin soporte' }).click();
  const region = page.getByRole('region', { name: `Justificar ${x.categoria}` });
  await llenarMonto(region.getByLabel('Valor'), 1_000);
  await region.getByLabel('Justificación').fill('Doble clic');
  await dobleClic(region.getByRole('button', { name: 'Guardar justificación' }));
  await page.waitForTimeout(1_500);
  const despues = (await panel.json(`/api/viajes/${viajeId}/conciliacion`)).categorias as { categoria: string; justificado: number }[];
  expect(despues.find((y) => y.categoria === x.categoria)!.justificado).toBe(1_000);
});

test('doble clic en Aprobar y en Guardar pago: un solo cierre y un solo pago', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const c = conductor(1);
  await enRevision(page, panel, api, c, true);
  const contar = async (tipo: string) =>
    ((await panel.json(`/api/conductores/${c.datos.id}/movimientos?pagina=1&tamano=50`)).items as { tipo: string }[]).filter((m) => m.tipo === tipo).length;
  await dobleClic(await abrirAprobacionEnRojo(page));
  await expect(page.getByRole('region', { name: 'Expediente del viaje' })).toBeVisible();
  await page.waitForTimeout(1_000);
  expect(await contar('CierreViaje')).toBe(1);

  await page.getByRole('button', { name: 'Registrar pago o descuento' }).click();
  await page.getByLabel('Tipo').selectOption('PagoEmpresa');
  await llenarMonto(page.getByLabel('Valor'), 1_000);
  await dobleClic(page.getByRole('button', { name: 'Guardar', exact: true }));
  await expect(page.getByRole('heading', { name: 'Registrar pago o descuento' })).toBeHidden();
  await page.waitForTimeout(1_000);
  expect(await contar('PagoEmpresa')).toBe(1);
});

test('H39 · dos clics casi en el mismo instante no registran el pago dos veces', async ({ page, guardias, api, conductor }) => {
  const panel = new ApiPanel(page, guardias);
  const c = conductor(1);
  const viajeId = await enRevision(page, panel, api, c, true);
  await aprobarViaje(panel, viajeId);
  await page.reload();
  await abrirDetalleViaje(page, PLACA);
  await page.getByRole('button', { name: 'Registrar pago o descuento' }).click();
  await page.getByLabel('Tipo').selectOption('PagoEmpresa');
  await llenarMonto(page.getByLabel('Valor'), 1_000);
  // dblclick() también lo duplica en Chromium, pero en WebKit llega más despacio y no.
  await page.getByRole('button', { name: 'Guardar', exact: true }).evaluate((b: HTMLElement) => { b.click(); b.click(); });
  await expect(page.getByRole('heading', { name: 'Registrar pago o descuento' })).toBeHidden();
  await page.waitForTimeout(1_000);
  const pagos = ((await panel.json(`/api/conductores/${c.datos.id}/movimientos?pagina=1&tamano=50`)).items as { tipo: string }[]).filter((m) => m.tipo === 'PagoEmpresa');
  test.fail(!process.env.E2E_VER_HALLAZGOS, 'H39: el botón se deshabilita al redibujar; un segundo clic antes de eso envía otro pago y la API no reconoce el repetido.');
  expect(pagos).toHaveLength(1);
});
