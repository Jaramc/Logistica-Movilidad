import type { Page } from '@playwright/test';
import type { UsuarioSembrado } from '../../soporte/apiE2E';
import { claveAlAzar } from '../../soporte/claves';
import { test, expect } from '../../soporte/fixtures';
import { irA } from '../../soporte/panel';
import { codigoTotp } from '../../soporte/totp';

/** "Recordar este equipo por 30 días" en el 2FA, por la interfaz y con el reloj E2E. */

test.use({ semillaPorPrueba: true });

const COOKIE = '__Host-logistica-recordar';
const casilla = (page: Page) => page.getByRole('checkbox', { name: 'Recordar este equipo por 30 días' });
const salir = (page: Page) => page.getByRole('button', { name: 'Cerrar sesión' });
const pasoDelCodigo = (page: Page) => page.getByRole('heading', { name: 'Verificación en dos pasos' });

/**
 * Cierra sesión y espera la pantalla de inicio: navegar antes de que termine (el logout y el token
 * antiforgery nuevo) hace que WebKit reporte la petición abortada como error de la página.
 */
async function cerrarSesion(page: Page): Promise<void> {
  await salir(page).click();
  await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
  await page.waitForLoadState('networkidle');
}

async function contrasena(page: Page, usuario: UsuarioSembrado, password = usuario.password): Promise<void> {
  await page.goto('/');
  await page.getByLabel('Correo').fill(usuario.email);
  await page.getByLabel(/^Contraseña/).fill(password);
  await page.getByRole('button', { name: 'Continuar' }).click();
}

test('con la casilla, el siguiente inicio de sesión no pide el código; queda auditado y se puede olvidar', async ({ page, api, usuario, abrirSesion }) => {
  const revisor = usuario('revisor');
  await contrasena(page, revisor);
  await expect(casilla(page)).not.toBeChecked();
  await casilla(page).check();
  await page.getByLabel('Código de 6 dígitos').fill(await codigoTotp(revisor.claveTotp, api));
  await page.getByRole('button', { name: 'Verificar' }).click();
  await expect(salir(page)).toBeVisible();

  const cookie = (await page.context().cookies()).find((c) => c.name === COOKIE);
  expect(cookie).toMatchObject({ httpOnly: true, secure: true, sameSite: 'Strict', path: '/', domain: 'localhost' });
  expect(cookie!.expires).toBeGreaterThan(Date.now() / 1000 + 29 * 86_400);

  // Cerrar sesión no borra el recuerdo: entra solo con la contraseña, y con todos sus permisos.
  await cerrarSesion(page);
  await contrasena(page, revisor);
  await expect(salir(page)).toBeVisible();
  await irA(page, 'Conductores');
  await expect(page.getByText('CONDUCTOR UNO E2E').first()).toBeVisible();

  const admin = await abrirSesion('administrador');
  const auditoria = await admin.request.get('/api/auditoria?accion=SegundoFactorOmitido');
  expect((await auditoria.json()).totalCount).toBe(1);
  expect(await auditoria.text()).toContain(revisor.id);

  await page.getByRole('button', { name: 'Olvidar este equipo' }).click();
  await expect(page.getByText(/Este equipo ya no está recordado/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Olvidar este equipo' })).toHaveCount(0);
  await cerrarSesion(page);
  await contrasena(page, revisor);
  await expect(pasoDelCodigo(page)).toBeVisible();
});

test('sin la casilla, el siguiente inicio de sesión vuelve a pedir el código', async ({ page, api, usuario }) => {
  const consulta = usuario('consulta');
  await contrasena(page, consulta);
  await page.getByLabel('Código de 6 dígitos').fill(await codigoTotp(consulta.claveTotp, api));
  await page.getByRole('button', { name: 'Verificar' }).click();
  await expect(salir(page)).toBeVisible();
  expect((await page.context().cookies()).find((c) => c.name === COOKIE)).toBeUndefined();
  await expect(page.getByRole('button', { name: 'Olvidar este equipo' })).toHaveCount(0);

  await cerrarSesion(page);
  await contrasena(page, consulta);
  await expect(pasoDelCodigo(page)).toBeVisible();
});

async function recordarEquipo(page: Page, usuario: UsuarioSembrado, codigo: string): Promise<void> {
  await contrasena(page, usuario);
  await casilla(page).check();
  await page.getByLabel('Código de 6 dígitos').fill(codigo);
  await page.getByRole('button', { name: 'Verificar' }).click();
  await expect(page.getByRole('button', { name: 'Olvidar este equipo' })).toBeVisible();
}

test('cambiar la contraseña olvida el equipo sin cerrar la sesión abierta', async ({ page, api, usuario, guardias }) => {
  const consulta = usuario('consulta');
  await recordarEquipo(page, consulta, await codigoTotp(consulta.claveTotp, api));

  const nueva = claveAlAzar();
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')!.value;
  const r = await page.request.post('/api/auth/cambiar-password', {
    data: { passwordActual: consulta.password, passwordNueva: nueva }, headers: { 'X-XSRF-TOKEN': xsrf },
  });
  guardias.registrarRespuesta('POST', r.url(), r.status());
  expect(r.status()).toBe(204);

  await page.reload();
  await expect(salir(page)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Olvidar este equipo' })).toHaveCount(0);
  await cerrarSesion(page);
  await contrasena(page, consulta, nueva);
  await expect(pasoDelCodigo(page)).toBeVisible();
});

test('un usuario desactivado no entra con el equipo recordado, y al reactivarlo se le pide el código', async ({ page, api, usuario, abrirSesion }) => {
  const revisor = usuario('revisor', 1);
  await recordarEquipo(page, revisor, await codigoTotp(revisor.claveTotp, api));
  await cerrarSesion(page);

  const admin = await abrirSesion('administrador');
  const estado = async (activo: boolean) => {
    const xsrf = (await admin.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')!.value;
    const r = await admin.request.put(`/api/usuarios/${revisor.id}/estado`, { data: { activo }, headers: { 'X-XSRF-TOKEN': xsrf } });
    expect(r.status()).toBe(200);
  };
  await estado(false);
  await contrasena(page, revisor);
  await expect(page.getByText('Usuario o contraseña incorrectos.')).toBeVisible();
  await expect(salir(page)).toHaveCount(0);

  await estado(true);
  await contrasena(page, revisor);
  await expect(pasoDelCodigo(page)).toBeVisible();
});

test('el recuerdo vence a los 30 días aunque se use antes', async ({ page, api, usuario, olvidarSesiones }) => {
  const consulta = usuario('consulta', 1);
  await recordarEquipo(page, consulta, await codigoTotp(consulta.claveTotp, api));

  await api.avanzarReloj('29.00:00:00');
  olvidarSesiones();
  await contrasena(page, consulta);
  await expect(salir(page)).toBeVisible();

  await api.avanzarReloj('1.00:05:00');
  await contrasena(page, consulta);
  await expect(pasoDelCodigo(page)).toBeVisible();
});
