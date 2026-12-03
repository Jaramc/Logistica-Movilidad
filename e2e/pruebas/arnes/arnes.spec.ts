import { test, expect } from '../../soporte/fixtures';
import { esRecursoConError4xx } from '../../soporte/guardias';

/**
 * Bloque 2: el arnés funciona. Cada rol entra por la interfaz con 2FA, el conductor actúa por el
 * controlador de soporte y los guardias hacen fallar la prueba ante un dialog o un error de consola.
 */

test('anónimo: ve el inicio de sesión y la API le niega los datos', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
  expect((await page.request.get('/api/viajes')).status()).toBe(401);
});

for (const [rol, rolBackend] of [['consulta', 'Consulta'], ['revisor', 'Revisor'], ['administrador', 'Administrador']] as const) {
  test.describe(`rol ${rol}`, () => {
    test.use({ rol });

    test('entra con contraseña y TOTP, y la sesión guardada sirve en la siguiente prueba', async ({ page, usuario }) => {
      await page.goto('/');
      await expect(page.getByText(usuario(rol).nombre)).toBeVisible();
      await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
      const me = await (await page.request.get('/api/auth/me')).json();
      expect(me.roles ?? [me.rol]).toContain(rolBackend);
    });

    test('la sesión guardada se reutiliza sin volver a iniciar sesión', async ({ page }) => {
      await page.goto('/');
      await expect(page.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
      await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toHaveCount(0);
    });
  });
}

test.describe('conductor y dos sesiones a la vez', () => {
  test.use({ rol: 'administrador' });

  test('el viaje que abre el conductor aparece en la bandeja; el revisor lo ve en otra sesión', async ({ page, api, conductor, abrirSesion }) => {
    const c1 = conductor(1);
    await c1.crearPerfil();
    const viaje = await c1.abrirViaje({ placa: 'EEA101', flete: 2_000_000 });
    await c1.subirSoporte({ viaje, tipo: 'FacturaElectronica', valor: 120_000, categoria: 'ACPM', archivo: 'factura_qr_01.jpg' });
    const ciclo = await api.sincronizar();
    expect(ciclo.soportesLeidos).toBe(1);

    const viajes = await (await page.request.get('/api/viajes')).json();
    expect(JSON.stringify(viajes)).toContain('EEA101');

    await page.goto('/');
    await expect(page.getByText('EEA101').first()).toBeVisible();

    const revisor = await abrirSesion('revisor');
    await revisor.goto('/');
    await expect(revisor.getByText('EEA101').first()).toBeVisible();

    const publicado = await api.elemento('Viajes', viaje);
    expect(publicado.campos.EstadoSistema).toBe('Abierto');
  });
});

test.describe('guardias', () => {
  test('un 4xx de recurso no cuenta como error de consola; cualquier otro error sí', () => {
    expect(esRecursoConError4xx('Failed to load resource: the server responded with a status of 401 (Unauthorized)')).toBe(true);
    expect(esRecursoConError4xx('Failed to load resource: the server responded with a status of 500 (Internal Server Error)')).toBe(false);
    expect(esRecursoConError4xx('TypeError: x is undefined')).toBe(false);
  });

  // Estas dos pruebas deben fallar: comprueban que los guardias funcionan (no son hallazgos).
  test('un dialog hace fallar la prueba', async ({ page }) => {
    test.fail(true, 'Prueba del arnés: el guardia de dialogs debe fallar.');
    await page.goto('/');
    await page.evaluate(() => window.alert('xss'));
  });

  test('un error de consola hace fallar la prueba', async ({ page }) => {
    test.fail(true, 'Prueba del arnés: el guardia de consola debe fallar.');
    await page.goto('/');
    await page.evaluate(() => console.error('error de prueba del arnés'));
  });
});
