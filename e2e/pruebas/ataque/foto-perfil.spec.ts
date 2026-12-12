import type { Page } from '@playwright/test';
import { html, jpegLiso, pngEnorme, svg } from '../../soporte/archivos';
import { test, expect } from '../../soporte/fixtures';
import { ApiPanel, fila, irA } from '../../soporte/panel';

/** Foto de perfil en el navegador, con la CSP real: subirla, verla en todas partes, cambiarla y quitarla. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

type Usuario = { id: string; email: string; foto: string | null };

const foto = () => jpegLiso(800, 600, false);

const encabezado = (page: Page) => page.getByRole('banner');

async function subir(page: Page, contenido: Buffer, nombre = 'foto.jpg', mimeType = 'image/jpeg'): Promise<void> {
  await page.getByLabel('Elegir foto').setInputFiles({ name: nombre, mimeType, buffer: contenido });
}

/** La imagen cargó de verdad: un <img> bloqueado por la CSP o con error no tiene tamaño. */
const anchoReal = (page: Page, selector = 'header img') => page.locator(selector).first().evaluate((i) => (i as HTMLImageElement).naturalWidth);

async function subirPorApi(page: Page, id: string, buffer: Buffer): Promise<number> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')!.value;
  return (await page.request.put(`/api/usuarios/${id}/foto`, { multipart: { archivo: { name: 'foto.jpg', mimeType: 'image/jpeg', buffer } }, headers: { 'X-XSRF-TOKEN': token } })).status();
}

test('se sube desde Mi cuenta y se ve en el menú, en Usuarios y en la Auditoría; al quitarla vuelven las iniciales', async ({ page, guardias }) => {
  await page.goto('/');
  await expect(encabezado(page).getByTestId('avatar-iniciales')).toHaveText(/^[A-Z]{2}$/);
  await irA(page, 'Mi cuenta');
  await subir(page, foto());
  await expect(page.getByRole('img', { name: 'Su foto de perfil' })).toBeVisible();
  await expect.poll(() => anchoReal(page)).toBe(256);
  const yo = await new ApiPanel(page, guardias).json<Usuario>('/api/auth/me');

  await irA(page, 'Usuarios');
  await expect(fila(page, yo.email).locator('img')).toHaveAttribute('src', `/api/usuarios/${yo.id}/foto?v=${yo.foto}`);
  await irA(page, 'Auditoría');
  await expect(fila(page, 'FotoPerfilCambiada').locator('img')).toBeVisible();

  await irA(page, 'Mi cuenta');
  await page.getByRole('button', { name: 'Quitar foto' }).click();
  await expect(encabezado(page).getByTestId('avatar-iniciales')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Quitar foto' })).toHaveCount(0);
});

test('archivos que no son una foto: el servidor los rechaza y no cambia nada', async ({ page, guardias }) => {
  await page.goto('/');
  const panel = new ApiPanel(page, guardias);
  const yo = await panel.json<Usuario>('/api/auth/me');
  const jpeg = foto();
  expect(await subirPorApi(page, yo.id, Buffer.from(svg())), 'SVG con nombre de JPEG').toBe(415);
  expect(await subirPorApi(page, yo.id, pngEnorme(20_000)), 'PNG de 400 megapixeles').toBe(422);
  expect(await subirPorApi(page, yo.id, Buffer.concat([jpeg, Buffer.alloc(2 * 1024 * 1024)])), 'más de 2 MB').toBe(413);
  expect((await panel.json<Usuario>('/api/auth/me')).foto).toBeNull();

  // En la pantalla se ve el motivo.
  await irA(page, 'Mi cuenta');
  await subir(page, Buffer.from('no soy una foto'));
  await expect(page.getByRole('main').getByRole('alert')).toContainText('JPEG, PNG o WebP');
});

test('un Administrador quita la foto de otro, pero nadie sube la de otro', async ({ page, guardias, abrirSesion }) => {
  const consulta = await abrirSesion('consulta');
  await consulta.goto('/');
  const suya = await new ApiPanel(consulta, guardias).json<Usuario>('/api/auth/me');
  await irA(consulta, 'Mi cuenta');
  await subir(consulta, Buffer.concat([foto(), html()])); // el HTML pegado al final se pierde al recodificar
  await expect(consulta.getByRole('img', { name: 'Su foto de perfil' })).toBeVisible();
  const guardada = await consulta.request.get(`/api/usuarios/${suya.id}/foto`);
  expect(guardada.headers()['content-type']).toBe('image/webp');
  expect((await guardada.body()).toString('latin1')).not.toContain('<');

  await page.goto('/');
  expect(await subirPorApi(page, suya.id, foto())).toBe(403);
  await irA(page, 'Usuarios');
  guardias.esperarDialogo('confirm', /Quitar la foto/);
  await fila(page, suya.email).getByRole('button', { name: 'Quitar foto' }).click();
  await expect(fila(page, suya.email).getByTestId('avatar-iniciales')).toBeVisible();
});
