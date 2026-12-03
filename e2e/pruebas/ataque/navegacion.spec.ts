import { consultar } from '../../soporte/bloqueos';
import { viajeDeApp } from '../../soporte/escenarios';
import { URL_FRONTEND } from '../../soporte/entorno';
import { test, expect } from '../../soporte/fixtures';
import { iniciarSesionPorInterfaz } from '../../soporte/sesion';
import { abrirDetalleViaje, ApiPanel, irA, llenarMonto } from '../../soporte/panel';

/** Bloque 10: navegación. El panel no tiene rutas en la URL (H44): se prueba lo que sí aplica. */

test.use({ semillaPorPrueba: true });

const PLACA = 'EEA101';
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

test.describe('sin sesión', () => {
  test('cualquier ruta y cualquier parámetro de retorno llevan al inicio de sesión y nunca a otro dominio', async ({ page, api, usuario }) => {
    const salidas: string[] = [];
    page.on('framenavigated', (f) => { if (f === page.mainFrame() && !f.url().startsWith(URL_FRONTEND) && f.url() !== 'about:blank') salidas.push(f.url()); });
    for (const ruta of ['/viajes/1', '/usuarios', '/auditoria', '/no-existe', '/%2e%2e/%2e%2e/etc/passwd', '/?returnUrl=https://malo.invalid/', '/login?next=//malo.invalid', '/#https://malo.invalid']) {
      await page.goto(ruta);
      await expect(page.getByRole('heading', { name: 'Iniciar sesión' }), ruta).toBeVisible();
      await expect(page.locator('body'), ruta).not.toContainText(/root:|EEA101/);
    }
    // Iniciar sesión con un retorno hacia otro dominio: se queda en el panel.
    await page.route('**/*', async (r) => (r.request().isNavigationRequest() && new URL(r.request().url()).pathname === '/' && !r.request().url().includes('?')
      ? r.continue({ url: `${URL_FRONTEND}/?returnUrl=https://malo.invalid/` }) : r.fallback()));
    await iniciarSesionPorInterfaz(page, usuario('administrador'), api);
    expect(new URL(page.url()).origin).toBe(URL_FRONTEND);
    expect(salidas).toEqual([]);
  });
});

test.describe('con sesión', () => {
  test.use({ rol: 'administrador' });

  test('recargar en medio de un formulario no guarda nada y conserva la sesión', async ({ page, guardias, api, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await page.getByRole('button', { name: 'Registrar traslado' }).click();
    await llenarMonto(page.getByLabel('Valor'), 70_000);
    await page.reload();
    await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
    expect((await panel.json(`/api/viajes/${viajeId}`)).traslados).toEqual([]);
  });

  test('recargar y volver atrás después de guardar no repite el envío', async ({ page, guardias, api, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    const { viajeId } = await viajeDeApp(conductor(1), api, panel, { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await page.getByRole('button', { name: 'Registrar traslado' }).click();
    await llenarMonto(page.getByLabel('Valor'), 70_000);
    await page.getByRole('button', { name: 'Guardar traslado' }).click();
    await expect(page.getByRole('button', { name: 'Guardar traslado' })).toBeHidden();
    await page.reload();
    await page.goBack().catch(() => null);
    await page.goto('/');
    await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
    expect((await panel.json(`/api/viajes/${viajeId}`)).traslados).toHaveLength(1);
  });

  test('atrás después de cerrar sesión no muestra datos', async ({ page, guardias, api, conductor, olvidarSesiones }) => {
    await viajeDeApp(conductor(1), api, new ApiPanel(page, guardias), { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await page.goto('/?otra');
    await page.getByRole('button', { name: 'Cerrar sesión' }).click();
    await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
    olvidarSesiones();
    for (const paso of ['goBack', 'goForward'] as const) {
      await page[paso]();
      await expect(page.getByRole('heading', { name: 'Iniciar sesión' }), paso).toBeVisible();
      await expect(page.locator('body'), paso).not.toContainText(PLACA);
    }
  });

  test('la sesión vence en medio de una acción: no se guarda, se avisa y se puede volver a entrar', async ({ page, guardias, api, usuario, conductor, olvidarSesiones }) => {
    const { viajeId } = await viajeDeApp(conductor(1), api, new ApiPanel(page, guardias), { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await page.getByRole('button', { name: 'Registrar traslado' }).click();
    await llenarMonto(page.getByLabel('Valor'), 70_000);
    await api.avanzarReloj('1.00:00:00');
    olvidarSesiones();
    await page.getByRole('button', { name: 'Guardar traslado' }).click();
    await expect(page.getByText('Tu sesión expiró. Inicia sesión de nuevo.')).toBeVisible();
    await expect(page.locator('body')).not.toContainText(PLACA);
    expect(consultar(`SELECT count(*) FROM traslados WHERE viaje_id = ${viajeId}`)).toBe('0');
    await iniciarSesionPorInterfaz(page, usuario('administrador'), api);
    await abrirDetalleViaje(page, PLACA);
  });

  test('H44 · recargar el detalle de un viaje lo conserva y atrás vuelve a la bandeja', async ({ page, guardias, api, conductor }) => {
    await viajeDeApp(conductor(1), api, new ApiPanel(page, guardias), { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await page.reload();
    await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
    test.fail(marcarHallazgo, 'H44: el panel no tiene rutas en la URL.');
    await expect(page.getByRole('tablist', { name: 'Secciones del viaje' })).toBeVisible({ timeout: 3_000 });
  });

  test('H44 · una ruta que no existe lo dice', async ({ page }) => {
    await page.goto('/no-existe');
    await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
    test.fail(marcarHallazgo, 'H44: el panel no tiene rutas en la URL: muestra la bandeja.');
    await expect(page.getByText(/no existe|no encontrad/i)).toBeVisible({ timeout: 3_000 });
  });

  test('H48 · con el detalle de un viaje abierto, "Viajes" en el menú vuelve a la bandeja', async ({ page, guardias, api, conductor }) => {
    await viajeDeApp(conductor(1), api, new ApiPanel(page, guardias), { placa: PLACA });
    await page.goto('/');
    await abrirDetalleViaje(page, PLACA);
    await irA(page, 'Viajes');
    test.fail(marcarHallazgo, 'H48: la vista activa ya es Viajes y el menú no cierra el detalle.');
    await expect(page.getByRole('tablist', { name: 'Secciones del viaje' })).toBeHidden({ timeout: 3_000 });
  });
});
