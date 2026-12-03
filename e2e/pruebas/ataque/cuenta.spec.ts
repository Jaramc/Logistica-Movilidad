import { claveAlAzar } from '../../soporte/claves';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { test, expect } from '../../soporte/fixtures';
import { irA } from '../../soporte/panel';
import { codigoTotp } from '../../soporte/totp';

/** Mi cuenta: códigos de recuperación nuevos, con cualquier rol. */

test.use({ rol: 'consulta', semillaPorPrueba: true });

test('regenerar los códigos desde Mi cuenta: pide confirmar, los muestra una vez e invalida los anteriores', async ({ page, api, usuario, guardias, abrirSesion, browserName }) => {
  const yo = usuario('consulta');
  const entrarCon = async (codigo: string, quien = yo) => {
    const c = await ClienteHttp.crear(guardias);
    expect((await c.login(quien.email, quien.password)).status()).toBe(200);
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

  // También con un código vigente de la app. Con otro usuario, que entra con un código de recuperación: el TOTP de `yo`
  // ya se usó al iniciar sesión y habría que esperar hasta 30 s por el siguiente.
  const otro = usuario('consulta', 1);
  const c = await ClienteHttp.crear(guardias);
  expect((await c.login(otro.email, otro.password)).status()).toBe(200);
  expect((await c.loginRecuperacion(otro.codigosRecuperacion[0]!)).status()).toBe(200);
  const pagina = await abrirSesion('anonimo');
  await pagina.context().addCookies((await c.http.storageState()).cookies);
  await c.cerrar();
  await pagina.goto('/');
  await irA(pagina, 'Mi cuenta');
  await pagina.getByRole('radio', { name: /código de la app/ }).check();
  await pagina.getByLabel('Código de 6 dígitos').fill(await codigoTotp(otro.claveTotp, api));
  await pagina.getByRole('button', { name: 'Generar códigos nuevos' }).click();
  const deOtro = pagina.getByRole('list', { name: 'Códigos de recuperación' }).getByRole('listitem');
  await expect(deOtro).toHaveCount(10);
  const segundos = (await deOtro.allInnerTexts()).map((t) => t.trim());
  expect(await entrarCon(otro.codigosRecuperacion[1]!, otro)).toBe(401);
  expect(await entrarCon(segundos[9]!, otro)).toBe(200);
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
