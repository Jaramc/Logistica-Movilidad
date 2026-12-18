import { test, expect } from '../../soporte/fixtures';
import { iniciarSesionPorInterfaz } from '../../soporte/sesion';

/** Saludo de fiestas al iniciar sesión (del 1 de diciembre al 6 de enero). La fecha del navegador se fija. */

test.use({ semillaPorPrueba: true });

const saludo = (page: import('@playwright/test').Page) => page.getByRole('button', { name: /Felices fiestas/ });

test('en temporada, al iniciar sesión sale el saludo, se cierra con Esc y el panel se puede usar', async ({ page, api, usuario }) => {
  await page.clock.setFixedTime(new Date('2026-12-20T09:00:00-05:00'));
  await iniciarSesionPorInterfaz(page, usuario('revisor'), api);
  await expect(saludo(page)).toBeVisible();
  // No bloquea: el menú responde con el saludo encima.
  await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeEnabled();
  await page.keyboard.press('Escape');
  await expect(saludo(page)).toBeHidden();

  // Recargar no lo repite.
  await page.reload();
  await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
  await expect(saludo(page)).toHaveCount(0);
});

test('en temporada se va solo y también se cierra con un clic', async ({ page, api, usuario }) => {
  await page.clock.setFixedTime(new Date('2027-01-06T09:00:00-05:00'));
  await iniciarSesionPorInterfaz(page, usuario('consulta'), api);
  await saludo(page).click();
  await expect(saludo(page)).toBeHidden();
});

test('con "reducir movimiento" sale solo el mensaje, sin nieve ni luces', async ({ page, api, usuario }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.clock.setFixedTime(new Date('2026-12-20T09:00:00-05:00'));
  await iniciarSesionPorInterfaz(page, usuario('revisor'), api);
  await expect(saludo(page)).toBeVisible();
  await expect(page.locator('.festejo-copo')).toHaveCount(0);
  await expect(page.locator('.festejo-bombillo')).toHaveCount(0);
});

test('fuera de temporada no hay saludo', async ({ page, api, usuario }) => {
  await page.clock.setFixedTime(new Date('2027-02-15T09:00:00-05:00'));
  await iniciarSesionPorInterfaz(page, usuario('revisor'), api);
  await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
  await expect(saludo(page)).toHaveCount(0);
});
