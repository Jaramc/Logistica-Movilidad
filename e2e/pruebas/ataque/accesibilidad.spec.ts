import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { prepararViajeDeApp, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, ApiPanel, irA, pestana } from '../../soporte/panel';

/** Bloque 10: accesibilidad con axe. Las violaciones serias o críticas son hallazgos. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

/** Reglas de impacto serio o crítico que no cumple la pantalla, con cuántos elementos. */
async function graves(page: Page): Promise<string[]> {
  await page.waitForTimeout(400); // transiciones de color
  const { violations, passes } = await new AxeBuilder({ page }).analyze();
  expect(passes.length, 'axe revisó la pantalla').toBeGreaterThan(5);
  return violations.filter((v) => v.impact === 'serious' || v.impact === 'critical')
    .map((v) => `${v.impact} ${v.id}: ${v.nodes.map((n) => n.html.slice(0, 120)).join(' | ')}`);
}

async function viajeDecidido(page: Page, panel: ApiPanel, ...[c, api]: [Parameters<typeof viajeDeApp>[0], Parameters<typeof viajeDeApp>[1]]): Promise<void> {
  const { viajeId } = await viajeDeApp(c, api, panel, { placa: 'EEA101', conPlanilla: true });
  await prepararViajeDeApp(panel, viajeId, 'Aceptar');
  await page.goto('/');
}

test('sin violaciones graves: inicio de sesión, bandeja, Resumen, Conciliación, Auditoría y Mi cuenta', async ({ page, api, guardias, conductor, abrirSesion }) => {
  const anonimo = await abrirSesion('anonimo');
  await anonimo.goto('/');
  await expect(anonimo.getByLabel('Correo')).toBeVisible();
  expect.soft(await graves(anonimo), 'inicio de sesión').toEqual([]);
  await viajeDecidido(page, new ApiPanel(page, guardias), conductor(1), api);
  await expect(page.getByRole('row').filter({ hasText: 'EEA101' })).toBeVisible();
  expect.soft(await graves(page), 'bandeja').toEqual([]);
  await abrirDetalleViaje(page, 'EEA101');
  expect.soft(await graves(page), 'Resumen').toEqual([]);
  await pestana(page, 'Conciliación');
  await expect(page.getByRole('row', { name: /^Categoría/ }).first()).toBeVisible();
  expect.soft(await graves(page), 'Conciliación').toEqual([]);
  await irA(page, 'Auditoría');
  await expect(page.getByRole('row').nth(1)).toBeVisible();
  expect.soft(await graves(page), 'Auditoría').toEqual([]);
  await irA(page, 'Mi cuenta');
  await expect(page.getByRole('heading', { name: 'Mi cuenta' })).toBeVisible();
  expect.soft(await graves(page), 'Mi cuenta').toEqual([]);
});

for (const pantalla of ['Soportes', 'Alertas', 'Conductores'] as const) {
  test(`H47 · sin violaciones graves: ${pantalla}`, async ({ page, api, guardias, conductor }) => {
    await viajeDecidido(page, new ApiPanel(page, guardias), conductor(1), api);
    if (pantalla === 'Conductores') await irA(page, 'Conductores');
    else {
      await abrirDetalleViaje(page, 'EEA101');
      await pestana(page, pantalla);
    }
    await expect(page.getByTestId(/^soporte-/).or(page.getByRole('listitem', { name: /^Alerta/ })).or(page.getByRole('row').filter({ hasText: /CONDUCTOR/ })).first()).toBeVisible();
    const malas = await graves(page);
    const otras = malas.filter((m) => !m.startsWith('serious color-contrast'));
    if (otras.length > 0) throw new Error(`Violaciones que no son de contraste: ${otras.join('\n')}`);
    test.fail(marcarHallazgo, 'H47: contraste de color insuficiente (WCAG AA) en textos y botones.');
    expect(malas).toEqual([]);
  });
}
