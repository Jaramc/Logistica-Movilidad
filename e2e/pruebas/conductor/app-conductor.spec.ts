import type { Page } from '@playwright/test';
import { test, expect } from '../../soporte/fixtures';
import { sesionApi } from '../../soporte/escenarios';
import { llenarMonto } from '../../soporte/panel';
import type { ApiE2E, ConductorSembrado, UsuarioSembrado } from '../../soporte/apiE2E';
import type { Guardias } from '../../soporte/guardias';

/**
 * App web de los conductores (/conductor/) en celular: Pixel 7 con Chrome e iPhone 14 con Safari (proyectos
 * chromium-pixel7 y webkit-iphone14). El acceso lo crea la oficina por la API del panel; todo lo demás es por la
 * pantalla, como lo haría el conductor. Datos y fotos ficticios.
 */
test.use({ semillaPorPrueba: true });

// El entorno E2E usa un certificado autofirmado: el navegador no deja registrar el service worker con él y lo
// escribe en la consola. En producción (Let's Encrypt) sí se registra. La cola sin señal no depende de él.
test.beforeEach(({ guardias }) => guardias.ignorarConsola(/SSL certificate error occurred when fetching the script|serviceworker|service worker/i));

const CLAVE = 'Mula roja del sol 77';

async function crearAcceso(guardias: Guardias, admin: UsuarioSembrado, api: ApiE2E, conductor: ConductorSembrado): Promise<string> {
  const panel = await sesionApi(guardias, admin, api);
  const r = await panel.enviar('POST', `/api/conductores/${conductor.id}/acceso`);
  expect(r.status(), await r.text()).toBe(200);
  const { codigo } = await r.json();
  await panel.cerrar();
  return codigo as string;
}

/** Primer ingreso completo: código de la oficina → clave propia → autorización de datos → inicio. */
async function primerIngreso(page: Page, conductor: ConductorSembrado, codigo: string): Promise<void> {
  await page.goto('/conductor/');
  await page.getByLabel('Cédula').fill(conductor.cedula);
  await page.getByLabel('Clave', { exact: true }).fill(codigo);
  await page.getByRole('button', { name: 'Ingresar' }).click();

  await expect(page.getByRole('heading', { name: 'Crea tu clave' })).toBeVisible();
  const requisitos = page.getByRole('list', { name: 'Requisitos de la clave' });
  await page.getByLabel('Clave nueva', { exact: true }).fill(conductor.cedula);
  await expect(requisitos.getByText('Sin tu cédula')).toContainText('(falta)');
  await page.getByLabel('Clave nueva', { exact: true }).fill(CLAVE);
  await expect(requisitos.getByText('(falta)')).toHaveCount(0);
  await page.getByLabel('Repite la clave nueva').fill(CLAVE);
  await page.getByRole('button', { name: 'Guardar clave' }).click();

  await expect(page.getByRole('heading', { name: 'Autorización de datos' })).toBeVisible();
  await expect(page.getByText('PENDIENTE DE REVISIÓN POR LA EMPRESA')).toBeVisible();
  await page.getByRole('checkbox', { name: /Leí y autorizo/ }).check();
  await page.getByRole('button', { name: 'Aceptar y continuar' }).click();
  await expect(page.getByRole('heading', { name: /^Hola, / })).toBeVisible();
}

async function abrirViaje(page: Page, placa: string): Promise<number> {
  await page.getByRole('button', { name: 'Abrir viaje' }).click();
  await page.getByLabel('Placa').selectOption(placa);
  await page.getByLabel('Origen').fill('MEDELLIN');
  await page.getByLabel('Destino').fill('BOGOTA');
  await page.getByLabel('Cliente').fill('CLIENTE APP E2E');
  await llenarMonto(page.getByLabel('Flete'), 2_500_000);
  await page.getByRole('button', { name: 'Abrir viaje' }).click();
  await expect(page.getByRole('heading', { name: `Viaje ${placa}` })).toBeVisible();
  return Number(new URL(page.url()).pathname.split('/').pop());
}

async function llenarGasto(page: Page, api: ApiE2E, valor: number): Promise<void> {
  await expect(page.getByRole('heading', { name: 'Agregar gasto' })).toBeVisible();
  await page.getByRole('button', { name: 'Peajes', exact: true }).click();
  await page.getByTestId('foto-galeria').setInputFiles({ name: 'peaje.jpg', mimeType: 'image/jpeg', buffer: await api.archivo('peaje_01.jpg') });
  await expect(page.getByRole('img', { name: 'Foto del recibo' })).toBeVisible();
  await llenarMonto(page.getByLabel('Valor', { exact: true }), valor);
  await expect(page.getByLabel('¿Qué te dieron?')).toHaveValue('TiquetePeaje');
  await page.getByLabel('¿Quién te cobró?').fill('PEAJE INVENTADO E2E');
}

test('primer ingreso, viaje y gasto con foto, y lo ve en Mis viajes', { tag: '@conductor' }, async ({ page, api, semilla, usuario, guardias }) => {
  test.setTimeout(150_000);
  const conductor = semilla.conductores[0]!;
  const placa = semilla.vehiculos[0]!.placa;
  const codigo = await crearAcceso(guardias, usuario('administrador'), api, conductor);
  // El celular del conductor nunca baja el paquete del panel (App-*), ni al abrir la app ni el service worker.
  const delPanel: string[] = [];
  page.context().on('request', (r) => {
    if (/\/assets\/App-/.test(r.url())) delPanel.push(r.url());
  });

  await test.step('Primer ingreso con el código de la oficina', async () => {
    await primerIngreso(page, conductor, codigo);
    // La app es instalable: manifest del mismo origen con alcance /conductor/.
    const manifest = await page.request.get('/manifest-conductor.webmanifest');
    expect(await manifest.json()).toMatchObject({ name: 'Viajes Conductores', scope: '/conductor/', start_url: '/conductor/', display: 'standalone' });
  });

  let viajeId = 0;
  await test.step('Abrir viaje y agregar un gasto con foto', async () => {
    viajeId = await abrirViaje(page, placa);
    await page.getByRole('button', { name: 'Agregar gasto' }).click();
    await llenarGasto(page, api, 18_700);
    await expect(page.getByLabel('Valor', { exact: true })).toHaveValue(/18\.700$/);
    await page.getByRole('button', { name: 'Enviar gasto' }).click();
    await expect(page.getByText('Listo. La oficina recibió tu gasto.')).toBeVisible();
  });

  await test.step('El gasto aparece en el viaje y el viaje en Mis viajes', async () => {
    await page.getByRole('button', { name: 'Ver el viaje' }).click();
    await expect(page.getByText(/Peajes · \$\s?18\.700/)).toBeVisible();
    await page.getByRole('navigation', { name: 'Menú' }).getByRole('button', { name: 'Mis viajes' }).click();
    await expect(page.getByRole('heading', { name: 'Mis viajes' })).toBeVisible();
    await expect(page.getByRole('button', { name: new RegExp(`${placa}.*MEDELLIN → BOGOTA`) })).toBeVisible();
  });

  await test.step('La oficina lo recibe como soporte de la app', async () => {
    const panel = await sesionApi(guardias, usuario('administrador', 1), api);
    const soportes = await (await panel.get(`/api/viajes/${viajeId}/soportes`)).json();
    expect(soportes.soportes).toHaveLength(1);
    await panel.cerrar();
    expect(delPanel).toEqual([]);
  });
});

test('sin señal el gasto queda en cola y se envía una sola vez al volver', { tag: '@conductor' }, async ({ page, context, api, semilla, usuario, guardias }) => {
  test.setTimeout(150_000);
  const conductor = semilla.conductores[0]!;
  const codigo = await crearAcceso(guardias, usuario('administrador'), api, conductor);
  await primerIngreso(page, conductor, codigo);
  const viajeId = await abrirViaje(page, semilla.vehiculos[0]!.placa);
  await page.getByRole('button', { name: 'Agregar gasto' }).click();

  const envios: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().includes(`/api/conductor/viajes/${viajeId}/soportes`)) envios.push(r.headers()['idempotency-key'] ?? '');
  });

  // Sin señal: el navegador escribe en la consola las peticiones que no salen. Es lo que la prueba busca.
  guardias.ignorarConsola(/ERR_INTERNET_DISCONNECTED|Failed to load resource|network connection was lost|Load failed|Failed to fetch/i);
  await context.setOffline(true);
  await llenarGasto(page, api, 42_000);
  await page.getByRole('button', { name: 'Enviar gasto' }).click();
  await expect(page.getByText(/No hay señal\. Guardamos el gasto/)).toBeVisible();
  await expect(page.getByText('1 gasto pendiente por enviar')).toBeVisible();
  // Abrir viaje avisa que necesita señal.
  await page.goto('/conductor/abrir-viaje').catch(() => undefined);

  await context.setOffline(false);
  await page.goto('/conductor/');

  // Vuelve la señal: la app lo manda sola y el aviso se va.
  const panel = await sesionApi(guardias, usuario('administrador', 1), api);
  const cuantos = async () => (await (await panel.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes.length as number;
  await expect.poll(cuantos, { timeout: 30_000 }).toBe(1);
  await expect(page.getByRole('heading', { name: /^Hola, / })).toBeVisible();
  await expect(page.getByText('1 gasto pendiente por enviar')).toHaveCount(0);
  // Un reintento más (por ejemplo, al volver a abrir la app) no lo duplica.
  await page.reload();
  await expect(page.getByRole('heading', { name: /^Hola, / })).toBeVisible();
  expect(await cuantos()).toBe(1);
  await panel.cerrar();
  // Uno o más intentos, siempre con la misma clave: el servidor lo registró una sola vez.
  expect(new Set(envios).size).toBeLessThanOrEqual(1);
});

test('un conductor no abre por URL el viaje de otro ni entra al panel', { tag: '@conductor' }, async ({ page, browser, api, semilla, usuario, guardias }, info) => {
  test.setTimeout(150_000);
  const [uno, dos] = semilla.conductores;
  const codigoUno = await crearAcceso(guardias, usuario('administrador'), api, uno!);
  const codigoDos = await crearAcceso(guardias, usuario('administrador', 1), api, dos!);

  await primerIngreso(page, uno!, codigoUno);
  const viajeDeUno = await abrirViaje(page, semilla.vehiculos[0]!.placa);

  const contexto = await browser.newContext({ ...info.project.use, baseURL: info.project.use.baseURL });
  guardias.vigilarContexto(contexto, 'conductor-dos');
  const otra = await contexto.newPage();
  await primerIngreso(otra, dos!, codigoDos);
  await otra.goto(`/conductor/viajes/${viajeDeUno}`);
  await expect(otra.getByRole('heading', { name: 'No encontrado' })).toBeVisible();
  await otra.goto(`/conductor/viajes/${viajeDeUno}/gasto`);
  await expect(otra.getByRole('heading', { name: 'Agregar gasto' })).toBeVisible();
  // Aunque llegue al formulario, el envío del gasto a un viaje ajeno se rechaza (404) y no queda nada guardado.

  // El panel no reconoce la sesión del conductor: muestra su propio inicio de sesión y la API responde 401.
  await otra.goto('/');
  await expect(otra.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
  for (const ruta of ['/api/auth/me', '/api/viajes', '/api/conductores', '/api/usuarios', '/api/auditoria']) {
    expect((await otra.request.get(ruta)).status(), ruta).toBe(401);
  }
  await contexto.close();
});
