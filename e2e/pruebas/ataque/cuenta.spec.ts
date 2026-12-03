import { claveAlAzar } from '../../soporte/claves';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { test, expect } from '../../soporte/fixtures';
import { irA } from '../../soporte/panel';
import { codigoTotp } from '../../soporte/totp';

/** Mi cuenta: códigos de recuperación nuevos, con cualquier rol. */

test.use({ rol: 'consulta', semillaPorPrueba: true });

test('regenerar los códigos desde Mi cuenta: pide confirmar, los muestra una vez e invalida los anteriores', async ({ page, api, usuario, guardias, browserName }) => {
  const yo = usuario('consulta');
  const entrarCon = async (codigo: string) => {
    const c = await ClienteHttp.crear(guardias);
    expect((await c.login(yo.email, yo.password)).status()).toBe(200);
    const estado = (await c.loginRecuperacion(codigo)).status();
    await c.cerrar();
    return estado;
  };
  const lista = page.getByRole('list', { name: 'Códigos de recuperación' });
  const generar = page.getByRole('button', { name: 'Generar códigos nuevos' });
  const leer = async () => {
    await expect(lista.getByRole('listitem')).toHaveCount(10);
    return (await lista.getByRole('listitem').allInnerTexts()).map((t) => t.trim());
  };
  await page.goto('/');
  await irA(page, 'Mi cuenta');

  // Con otra contraseña no se generan y los anteriores siguen sirviendo.
  await page.getByLabel(/^Contraseña/).fill(claveAlAzar());
  await generar.click();
  await expect(page.locator('main').getByRole('alert')).toContainText('no es correct');
  expect(await entrarCon(yo.codigosRecuperacion[0]!)).toBe(200);

  await page.getByLabel(/^Contraseña/).fill(yo.password);
  await generar.click();
  const primeros = await leer();
  expect(primeros.filter((c) => yo.codigosRecuperacion.includes(c))).toEqual([]);
  if (browserName === 'chromium') await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.getByRole('button', { name: 'Copiar' }).click();
  await expect(page.getByText('Códigos copiados')).toBeVisible();
  if (browserName === 'chromium') expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(primeros.join('\n'));
  expect(await entrarCon(yo.codigosRecuperacion[1]!)).toBe(401);
  expect(await entrarCon(primeros[0]!)).toBe(200);

  // Solo se muestran una vez: al salir de la pantalla ya no están.
  await irA(page, 'Viajes');
  await irA(page, 'Mi cuenta');
  await expect(generar).toBeVisible();
  await expect(lista).toHaveCount(0);

  // También con un código vigente de la app.
  await page.getByRole('radio', { name: /código de la app/ }).check();
  await page.getByLabel('Código de 6 dígitos').fill(await codigoTotp(yo.claveTotp, api));
  await generar.click();
  const segundos = await leer();
  expect(await entrarCon(primeros[1]!)).toBe(401);
  expect(await entrarCon(segundos[9]!)).toBe(200);
});

test.describe('sesiones en la pantalla de Usuarios', () => {
  test.use({ rol: 'administrador' });

  test('el administrador ve la sesión de otro usuario y la cierra; queda auditado', async ({ page, usuario, guardias }) => {
    const consulta = usuario('consulta', 1);
    const victima = await ClienteHttp.crear(guardias);
    expect((await victima.login(consulta.email, consulta.password)).status()).toBe(200);
    expect((await victima.loginRecuperacion(consulta.codigosRecuperacion[0]!)).status()).toBe(200);
    expect((await victima.get('/api/viajes')).status()).toBe(200);

    await page.goto('/');
    await irA(page, 'Usuarios');
    await page.getByRole('row', { name: new RegExp(consulta.email) }).getByRole('button', { name: 'Sesiones', exact: true }).click();
    const panel = page.getByRole('region', { name: `Sesiones de ${consulta.email}` });
    await expect(panel.getByRole('listitem')).toHaveCount(1);
    guardias.esperarDialogo('confirm', /Cerrar las sesiones abiertas/);
    await panel.getByRole('button', { name: 'Cerrar todas' }).click();
    await expect(panel.getByText('No tiene sesiones abiertas.')).toBeVisible();

    expect((await victima.get('/api/viajes')).status()).toBe(401);
    const auditoria = await page.request.get('/api/auditoria?accion=SesionesCerradas');
    expect(await auditoria.text()).toContain(consulta.id);
  });
});
