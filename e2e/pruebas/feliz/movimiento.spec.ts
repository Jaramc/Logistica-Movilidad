import type { Page } from '@playwright/test';
import { viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, ApiPanel, irA, pestana } from '../../soporte/panel';

/** Las animaciones son cortas, respetan "reducir movimiento" y el foco con teclado se ve. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

/** Cuenta las animaciones que empiezan y guarda la más larga (sin contar las de carga, que se repiten). */
async function vigilar(page: Page): Promise<() => Promise<{ total: number; maxima: number }>> {
  await page.evaluate(() => {
    const w = window as unknown as { animaciones: { total: number; maxima: number } };
    w.animaciones = { total: 0, maxima: 0 };
    const anotar = (e: Event) => {
      for (const a of (e.target as Element).getAnimations()) {
        const t = a.effect!.getComputedTiming();
        w.animaciones.total++;
        if (t.iterations !== Infinity) w.animaciones.maxima = Math.max(w.animaciones.maxima, Number(t.duration));
      }
    };
    document.addEventListener('animationstart', anotar, true);
    document.addEventListener('transitionrun', anotar, true);
  });
  return () => page.evaluate(() => (window as unknown as { animaciones: { total: number; maxima: number } }).animaciones);
}

async function recorrer(page: Page): Promise<void> {
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await page.getByTestId(/^soporte-/).getByRole('button', { name: 'Aceptar' }).click();
  await page.getByRole('button', { name: 'Confirmar aceptación' }).click();
  await expect(page.getByTestId('totales-soportes')).toContainText('120.000');
  await irA(page, 'Conductores');
  await expect(page.getByRole('row').nth(1)).toBeVisible();
}

for (const reducido of [false, true]) {
  test(reducido ? 'con "reducir movimiento" no se anima nada' : 'ninguna animación pasa de 250 ms', async ({ page, api, guardias, conductor }) => {
    await page.emulateMedia({ reducedMotion: reducido ? 'reduce' : 'no-preference' });
    await viajeDeApp(conductor(1), api, new ApiPanel(page, guardias), { placa: 'EEA101', conPlanilla: true });
    await page.goto('/');
    await expect(page.getByRole('row').filter({ hasText: 'EEA101' })).toBeVisible();
    const medir = await vigilar(page);
    await recorrer(page);
    const { total, maxima } = await medir();
    if (reducido) expect(total).toBe(0);
    else {
      expect(total).toBeGreaterThan(5);
      expect(maxima).toBeLessThanOrEqual(250);
    }
  });
}

test('con el teclado, el foco se ve en el menú, los botones y los campos', async ({ page, browserName }) => {
  // En Safari (WebKit), Tab solo pasa por los campos; Opción+Tab recorre también botones y enlaces.
  const tab = browserName === 'webkit' ? 'Alt+Tab' : 'Tab';
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Viajes' })).toBeVisible();
  const invisibles: string[] = [];
  const vistos = new Set<string>();
  for (let i = 0; i < 25; i++) {
    await page.keyboard.press(tab);
    await page.waitForTimeout(220); // el borde de los campos cambia con una transición
    const foco = await page.evaluate(() => {
      const e = document.activeElement!;
      if (e === document.body) return null;
      const s = getComputedStyle(e);
      return { nombre: `${e.tagName} ${e.getAttribute('aria-label') ?? e.textContent?.trim().slice(0, 30)}`, seVe: (s.outlineStyle !== 'none' && parseFloat(s.outlineWidth) >= 2) || s.boxShadow.includes('3px') };
    });
    if (!foco) continue;
    vistos.add(foco.nombre.split(' ')[0]!);
    if (!foco.seVe) invisibles.push(foco.nombre);
  }
  expect([...vistos].sort()).toEqual(expect.arrayContaining(['BUTTON', 'INPUT', 'SELECT']));
  expect(invisibles).toEqual([]);
});
