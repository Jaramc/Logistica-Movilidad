import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { request, type APIResponse, type Page } from '@playwright/test';
import { leerEntorno, RAIZ_E2E } from '../../soporte/entorno';
import { prepararViajeDeApp, sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, ApiPanel, irA, pestana } from '../../soporte/panel';

/**
 * Bloque 10: encabezados y errores. En producción los archivos del frontend los sirve Caddy
 * (infra/produccion/pruebas/encabezados.sh prueba sus encabezados). Aquí se prueba que el panel funcione con la CSP de
 * SECURITY.md y que no pida nada a otro origen.
 */

test.use({ semillaPorPrueba: true });

const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

/** Trazas, tipos de .NET, SQL o rutas del servidor en una respuesta de error. */
const INTERNOS = /\bat [A-Z]\w+\.|Exception\b|StackTrace|Npgsql|EntityFramework|Microsoft\.|System\.|SELECT |\/Users\/|\/home\/|\.cs\b|:line \d/;

function revisarEncabezados(r: APIResponse, caso: string): void {
  const h = r.headers();
  const csp = h['content-security-policy'] ?? '';
  expect.soft(csp, `${caso}: CSP`).toContain("default-src 'none'");
  expect.soft(csp, `${caso}: CSP`).toContain("frame-ancestors 'none'");
  expect.soft(csp, `${caso}: CSP`).not.toContain('unsafe-inline');
  expect.soft(h['x-frame-options'], `${caso}: X-Frame-Options`).toBe('DENY');
  expect.soft(h['x-content-type-options'], `${caso}: nosniff`).toBe('nosniff');
  expect.soft(h['referrer-policy'], `${caso}: Referrer-Policy`).toBe('no-referrer');
  expect.soft(h['cache-control'], `${caso}: Cache-Control`).toContain('no-store');
  expect.soft(h.server, `${caso}: Server`).toBeUndefined();
  expect.soft(h['x-powered-by'], `${caso}: X-Powered-By`).toBeUndefined();
}

test('la API manda los encabezados de seguridad en toda respuesta y los errores no traen detalles internos', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const revisor = await sesionApi(guardias, usuario('revisor'), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  await prepararViajeDeApp(admin, viajeId, 'Aceptar');
  expect((await admin.enviar('POST', `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' })).status()).toBe(200);
  const [s] = (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes;
  const { urlFrontend } = leerEntorno();
  const anonimo = await request.newContext({ baseURL: urlFrontend, ignoreHTTPSErrors: true });
  const casos: [string, number, Promise<APIResponse>][] = [
    ['lista', 200, admin.get('/api/viajes')],
    ['foto', 200, admin.get(`/api/soportes/${s.id}/archivos/${s.archivos[0].id}`)],
    ['expediente PDF', 200, admin.get(`/api/viajes/${viajeId}/expediente.pdf`)],
    ['antiforgery', 204, admin.get('/api/auth/antiforgery')],
    ['sin sesión', 401, anonimo.get('/api/viajes')],
    ['ruta inexistente sin sesión', 401, anonimo.get('/api/no-existe')],
    ['ruta inexistente', 404, admin.get('/api/no-existe')],
    ['viaje inexistente', 404, admin.get('/api/viajes/999999')],
    ['id no numérico', 404, admin.get('/api/viajes/abc')],
    ['sin permiso', 403, revisor.get('/api/usuarios')],
    ['sin CSRF', 400, anonimo.post('/api/auth/login', { data: { email: 'a@b.co', password: 'x' } })],
    ['método no permitido', 405, admin.enviar('DELETE', '/api/viajes')],
    ['cuerpo que no es JSON', 415, admin.enviar('POST', '/api/viajes', 'esto no es json')],
    ['regla de negocio', 409, admin.enviar('POST', `/api/viajes/${viajeId}/aprobar`, {})],
    ['validación', 422, admin.enviar('POST', `/api/conductores/1/pagos`, { viajeId: null, tipo: 'Otro', valor: -1, fecha: '2026-11-02' })],
  ];
  for (const [caso, codigo, peticion] of casos) {
    const r = await peticion;
    expect.soft(r.status(), caso).toBe(codigo);
    revisarEncabezados(r, caso);
    if (codigo >= 400) {
      expect.soft(r.headers()['content-type'], `${caso}: tipo`).toMatch(/application\/(problem\+)?json/);
      expect.soft(await r.text(), `${caso}: detalles internos`).not.toMatch(INTERNOS);
    }
  }
  await anonimo.dispose();
});

test('H45 · pedir el token antiforgery por http, sin el proxy, no da 500', { tag: '@api' }, async () => {
  const directo = await request.newContext({ baseURL: leerEntorno().urlBackend });
  const r = await directo.get('/api/auth/antiforgery');
  const texto = await r.text();
  revisarEncabezados(r, 'http directo');
  if (INTERNOS.test(texto)) throw new Error('La respuesta trae detalles internos.');
  test.fail(marcarHallazgo, 'H45: las cookies exigen HTTPS y la API lanza una excepción en vez de redirigir o responder 4xx.');
  expect(r.status()).toBeLessThan(500);
});

/** Sirve los documentos HTML con los encabezados que SECURITY.md recomienda para Caddy y junta las violaciones. */
async function conCspDeProduccion(page: Page): Promise<string[]> {
  const csp = /Content-Security-Policy "([^"]+)"/.exec(readFileSync(join(RAIZ_E2E, '..', 'SECURITY.md'), 'utf8'))?.[1];
  if (!csp) throw new Error('SECURITY.md no trae la CSP recomendada.');
  expect(csp).not.toContain('unsafe-');
  const violaciones: string[] = [];
  await page.exposeFunction('anotarViolacion', (v: string) => { violaciones.push(v); });
  await page.addInitScript(() => document.addEventListener('securitypolicyviolation', (e) => {
    (window as unknown as { anotarViolacion: (v: string) => void }).anotarViolacion(`${e.effectiveDirective} ${e.blockedURI}`);
  }));
  await page.route((u) => !u.pathname.startsWith('/api/') && u.hostname === 'localhost', async (ruta) => {
    if (ruta.request().resourceType() !== 'document') return ruta.fallback();
    const r = await ruta.fetch();
    await ruta.fulfill({ response: r, headers: { ...r.headers(), 'content-security-policy': csp } });
  });
  return violaciones;
}

/** Anota todo lo que pide la página: lo que sale del origen del panel y las fuentes que descarga. */
function vigilarOrigenes(page: Page) {
  const urls: { url: string; tipo: string }[] = [];
  page.on('request', (r) => urls.push({ url: r.url(), tipo: r.resourceType() }));
  const propio = new URL(leerEntorno().urlFrontend).origin;
  return {
    ajenos: () => [...new Set(urls.map((u) => u.url).filter((u) => /^(https?|wss?):/.test(u) && new URL(u).origin !== propio))],
    fuentes: () => [...new Set(urls.filter((u) => u.tipo === 'font').map((u) => u.url))],
  };
}

async function recorrerPanel(page: Page): Promise<void> {
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  for (const p of ['Soportes', 'Conciliación', 'Alertas', 'Resumen'] as const) await pestana(page, p);
  for (const v of ['Conductores', 'Vehículos', 'Historial', 'Reportes', 'Usuarios', 'Auditoría'] as const) await irA(page, v);
  await page.waitForTimeout(500);
}

test.describe('panel', () => {
  test.use({ rol: 'administrador' });

  test('H46 · el panel no viola la CSP que recomienda SECURITY.md', async ({ page, api, guardias, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    await viajeDeApp(conductor(1), api, panel, { placa: 'EEA101', conPlanilla: true });
    const violaciones = await conCspDeProduccion(page);
    await recorrerPanel(page);
    expect([...new Set(violaciones)]).toEqual([]);
  });

  test('el panel no pide nada a otro origen: las fuentes salen de la propia app', async ({ page, api, guardias, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    await viajeDeApp(conductor(1), api, panel, { placa: 'EEA101', conPlanilla: true });
    const pedidos = vigilarOrigenes(page);
    await recorrerPanel(page);
    expect(pedidos.ajenos()).toEqual([]);
    // Que no pida nada afuera no basta: las fuentes propias tienen que existir, llegar y poder usarse.
    expect(pedidos.fuentes(), 'fuentes descargadas').not.toEqual([]);
    for (const f of pedidos.fuentes()) expect(new URL(f).pathname).toMatch(/^\/assets\/.+\.woff2$/);
    const cargadas = await page.evaluate(async () => {
      const pesos = { 'Plus Jakarta Sans': [300, 400, 500, 600, 700, 800], 'JetBrains Mono': [400, 500, 600] };
      const faltan: string[] = [];
      for (const [familia, lista] of Object.entries(pesos)) {
        for (const peso of lista) {
          const caras = await document.fonts.load(`${peso} 16px "${familia}"`, 'Año');
          if (!caras.some((c) => c.weight === String(peso) && c.status === 'loaded')) faltan.push(`${familia} ${peso}`);
        }
      }
      return faltan;
    });
    expect(cargadas, 'pesos que no cargaron').toEqual([]);
    expect(pedidos.ajenos()).toEqual([]);
  });
});

test('el inicio de sesión no pide nada a otro origen', async ({ page }) => {
  const pedidos = vigilarOrigenes(page);
  await page.goto('/');
  await expect(page.locator('input[type="password"]')).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  expect(pedidos.ajenos()).toEqual([]);
});
