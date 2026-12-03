import { randomUUID } from 'node:crypto';
import { test, expect } from '../../soporte/fixtures';
import type { ApiE2E, UsuarioSembrado } from '../../soporte/apiE2E';
import { reiniciarBackend } from '../../soporte/backend';
import { ClienteHttp, problemaSinTraza } from '../../soporte/clienteHttp';
import type { Guardias } from '../../soporte/guardias';
import { iniciarSesionPorInterfaz } from '../../soporte/sesion';
import { codigoTotp, codigoTotpEn } from '../../soporte/totp';

/**
 * Bloque 4: ataques de autenticación y sesión. El backend corre con los límites de login de
 * producción (5 por minuto por IP y por usuario, e2e/README.md) y se reinicia antes de cada prueba
 * para que los contadores empiecen en cero (la base y las llaves de las sesiones se conservan).
 * Todas las peticiones de login salen de la misma IP (127.0.0.1): cada prueba cabe en 5 intentos.
 *
 * Las pruebas con la etiqueta @api no usan el navegador: corren una vez, en el proyecto "api"
 * (playwright.config.ts). La de las cookies corre en los 4 proyectos de navegador.
 */

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

const COOKIE_SESION = '__Host-logistica';
const RUTAS_DE_ACCESO = new Set(['/api/auth/antiforgery', '/api/auth/login', '/api/auth/login-2fa', '/api/auth/login-recuperacion']);

test.beforeEach(() => reiniciarBackend({ limitesProduccion: true }));
test.afterAll(() => reiniciarBackend());

/**
 * Sesión completa por la API: contraseña y segundo factor (2 intentos del límite por IP).
 * Ningún usuario usa dos códigos TOTP en este archivo (no se espera el siguiente código): cada
 * prueba usa usuarios distintos y, para un segundo inicio de sesión, el primer código de
 * recuperación (por H10, solo el primero es confiable).
 *
 * Usuarios: administrador 0 (auditoría), 1 (se bloquea), 2 y 3; revisor 0, 1 y 2; consulta 0 y 1.
 */
async function sesionApi(guardias: Guardias, usuario: UsuarioSembrado, api: ApiE2E, metodo: 'totp' | 'recuperacion' = 'totp'): Promise<ClienteHttp> {
  const cliente = await ClienteHttp.crear(guardias);
  const r1 = await cliente.login(usuario.email, usuario.password);
  expect(r1.status(), await r1.text()).toBe(200);
  const r2 = metodo === 'totp'
    ? await cliente.login2fa(await codigoTotp(usuario.claveTotp, api))
    : await cliente.loginRecuperacion(usuario.codigosRecuperacion[0]!);
  expect(r2.status(), await r2.text()).toBe(200);
  return cliente;
}

test('contraseña errada repetida: bloquea la cuenta, limita las peticiones y no revela si el correo existe', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  // El segundo administrador: la cuenta queda bloqueada 15 minutos y las demás pruebas usan las otras.
  const revisor = usuario('administrador', 1);
  const cliente = await ClienteHttp.crear(guardias);

  const respuestas: string[] = [];
  for (let i = 0; i < 5; i++) {
    const r = await cliente.login(revisor.email, `contraseña equivocada ${i}`);
    expect(r.status()).toBe(401);
    respuestas.push(await problemaSinTraza(r));
  }
  expect(new Set(respuestas).size, 'el mensaje no cambia al bloquearse la cuenta').toBe(1);

  // Sexto intento, ya con la contraseña correcta: lo frena el límite de peticiones (429 con Retry-After).
  const limitado = await cliente.login(revisor.email, revisor.password);
  expect(limitado.status()).toBe(429);
  expect(Number(limitado.headers()['retry-after'])).toBeGreaterThan(0);
  expect(await limitado.text()).not.toContain(revisor.email);

  // Sin el límite (backend reiniciado), la contraseña correcta tampoco entra: la cuenta quedó bloqueada,
  // y la respuesta es la misma que para un correo que no existe.
  reiniciarBackend({ limitesProduccion: true });
  const bloqueada = await cliente.login(revisor.email, revisor.password);
  expect(bloqueada.status()).toBe(401);
  const inexistente = await cliente.login(`nadie-${randomUUID()}@e2e.test`, 'una contraseña cualquiera');
  expect(inexistente.status()).toBe(401);
  expect(await problemaSinTraza(bloqueada)).toBe(await problemaSinTraza(inexistente));
  expect(await problemaSinTraza(bloqueada)).toBe(respuestas[0]);

  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const auditoria = await (await admin.get('/api/auditoria?pagina=1&tamano=50&accion=CuentaBloqueada')).json();
  expect(auditoria.totalCount).toBe(1);
});

test('el mensaje de error es el mismo para un correo inexistente, una contraseña errada y un usuario inactivo', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 2), api);
  const consulta = usuario('consulta', 1);
  expect((await admin.enviar('PUT', `/api/usuarios/${consulta.id}/estado`, { activo: false })).status()).toBe(200);

  const cliente = await ClienteHttp.crear(guardias);
  const inexistente = await cliente.login(`nadie-${randomUUID()}@e2e.test`, 'una contraseña cualquiera');
  const errada = await cliente.login(usuario('revisor', 2).email, 'contraseña equivocada');
  const inactivo = await cliente.login(consulta.email, consulta.password);
  for (const r of [inexistente, errada, inactivo]) expect(r.status()).toBe(401);
  expect(await problemaSinTraza(errada)).toBe(await problemaSinTraza(inexistente));
  expect(await problemaSinTraza(inactivo)).toBe(await problemaSinTraza(inexistente));
  expect((await admin.enviar('PUT', `/api/usuarios/${consulta.id}/estado`, { activo: true })).status()).toBe(200);
});

test('el límite por IP no se salta cambiando X-Forwarded-For', { tag: '@api' }, async ({ guardias }) => {
  const cliente = await ClienteHttp.crear(guardias);
  const estados: number[] = [];
  for (let i = 0; i < 7; i++) {
    const r = await cliente.login(`ataque-${i}-${randomUUID()}@e2e.test`, 'una contraseña cualquiera', {
      'X-Forwarded-For': `203.0.113.${i + 1}`,
      'X-Real-IP': `203.0.113.${i + 1}`,
    });
    estados.push(r.status());
  }
  expect(estados.slice(0, 5)).toEqual([401, 401, 401, 401, 401]);
  expect(estados.slice(5)).toEqual([429, 429]);
});

test('contraseña correcta sin completar el 2FA: ninguna ruta de la API responde 2xx', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = usuario('administrador');
  const cliente = await ClienteHttp.crear(guardias);
  const r = await cliente.login(admin.email, admin.password);
  expect(r.status()).toBe(200);
  expect((await r.json()).requiere2fa).toBe(true);
  expect(await cliente.cookie('__Host-logistica-2fa')).toBeTruthy();
  expect(await cliente.cookie(COOKIE_SESION)).toBeUndefined();

  const documento = await api.openapi();
  const respondieron: string[] = [];
  let llamadas = 0;
  for (const [plantilla, operaciones] of Object.entries(documento.paths)) {
    if (RUTAS_DE_ACCESO.has(plantilla)) continue;
    const ruta = plantilla.replace(/\{[^}]*id[^}]*\}/gi, (p) => (/guid|usuario/i.test(p) ? randomUUID() : '1')).replace(/\{[^}]+\}/g, '1');
    for (const metodo of Object.keys(operaciones)) {
      const m = metodo.toUpperCase();
      const respuesta = m === 'GET' ? await cliente.get(ruta) : await cliente.enviar(m, ruta, {});
      llamadas++;
      if (respuesta.status() < 300) respondieron.push(`${m} ${plantilla} → ${respuesta.status()}`);
    }
  }
  expect(llamadas).toBeGreaterThan(40);
  expect(respondieron, 'rutas que respondieron 2xx con la sesión a medias').toEqual([]);
});

test('TOTP: un código viejo, uno de otro usuario y uno repetido se rechazan', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const revisor = usuario('revisor');
  const cliente = await ClienteHttp.crear(guardias);
  expect((await cliente.login(revisor.email, revisor.password)).status()).toBe(200);

  const viejo = await codigoTotpEn(revisor.claveTotp, api, -90); // tres pasos atrás
  expect((await cliente.login2fa(viejo)).status()).toBe(401);
  const deOtro = await codigoTotpEn(usuario('consulta').claveTotp, api);
  expect((await cliente.login2fa(deOtro)).status()).toBe(401);

  const bueno = await codigoTotpEn(revisor.claveTotp, api);
  expect((await cliente.login2fa(bueno)).status()).toBe(200);
  expect((await cliente.get('/api/auth/me')).status()).toBe(200);

  // El mismo código otra vez, en otra sesión: no se reutiliza (se reinicia el límite de 5 por minuto).
  reiniciarBackend({ limitesProduccion: true });
  const otro = await ClienteHttp.crear(guardias);
  expect((await otro.login(revisor.email, revisor.password)).status()).toBe(200);
  expect((await otro.login2fa(bueno)).status()).toBe(401);
  expect((await otro.get('/api/auth/me')).status()).toBe(401);
});

test('un código de recuperación no sirve dos veces', { tag: '@api' }, async ({ usuario, guardias }) => {
  const consulta = usuario('consulta');
  const codigo = consulta.codigosRecuperacion[0]!;

  const primera = await ClienteHttp.crear(guardias);
  expect((await primera.login(consulta.email, consulta.password)).status()).toBe(200);
  expect((await primera.loginRecuperacion(codigo)).status()).toBe(200);
  expect((await primera.get('/api/auth/me')).status()).toBe(200);

  const segunda = await ClienteHttp.crear(guardias);
  expect((await segunda.login(consulta.email, consulta.password)).status()).toBe(200);
  expect((await segunda.loginRecuperacion(codigo)).status()).toBe(401);
  expect((await segunda.get('/api/auth/me')).status()).toBe(401);
});

test('H10 · después de usar un código de recuperación, los demás siguen sirviendo', { tag: '@api' }, async ({ usuario, guardias }) => {
  // H10: UsuarioStore guarda los códigos como hash y sobrescribe ReplaceCodesAsync para aplicar el
  // hash. RedeemCodeAsync de Identity, al quitar el código usado, llama a ReplaceCodesAsync con los
  // restantes, que ya son hashes: se guarda el hash del hash y ninguno vuelve a servir (aunque
  // CountRecoveryCodesAsync siga diciendo que quedan 9).
  const consulta = usuario('consulta', 1);
  for (const [i, codigo] of consulta.codigosRecuperacion.slice(1, 3).entries()) {
    const cliente = await ClienteHttp.crear(guardias);
    expect((await cliente.login(consulta.email, consulta.password)).status()).toBe(200);
    test.fail(marcarHallazgo && i > 0, 'H10: después del primer código, los demás dejan de servir.');
    expect((await cliente.loginRecuperacion(codigo)).status(), `código ${codigo}`).toBe(200);
  }
});

test('la cookie de sesión es HttpOnly, Secure y SameSite=Strict, y __Host- (sin dominio)', async ({ page, api, usuario }) => {
  await iniciarSesionPorInterfaz(page, usuario('revisor', 1), api);
  const cookies = await page.context().cookies();
  for (const nombre of [COOKIE_SESION, '__Host-logistica-af']) {
    const c = cookies.find((x) => x.name === nombre);
    expect(c, nombre).toBeTruthy();
    expect(c!.httpOnly, `${nombre} HttpOnly`).toBe(true);
    expect(c!.secure, `${nombre} Secure`).toBe(true);
    expect(c!.sameSite, `${nombre} SameSite`).toBe('Strict');
    expect(c!.path).toBe('/');
    expect(c!.domain).toBe('localhost'); // host-only: el prefijo __Host- no admite Domain
    expect(c!.expires, `${nombre} es de sesión`).toBe(-1);
  }
  // XSRF-TOKEN no es HttpOnly a propósito (el frontend lo lee), pero sí Secure y Strict.
  const xsrf = cookies.find((x) => x.name === 'XSRF-TOKEN')!;
  expect(xsrf.httpOnly).toBe(false);
  expect(xsrf.secure).toBe(true);
  expect(xsrf.sameSite).toBe('Strict');
  expect(cookies.find((x) => x.name === '__Host-logistica-2fa')).toBeUndefined();
});

test('H08 · después de cerrar sesión, la cookie anterior ya no sirve', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  // H08: el logout solo borra la cookie en el navegador (SignOutAsync) y no cambia el security stamp.
  // Quien haya copiado la cookie sigue entrando hasta que venza (30 min de inactividad, 8 h máximo).
  const cliente = await sesionApi(guardias, usuario('administrador', 3), api);
  const copia = (await cliente.cookies()).filter((c) => c.name.startsWith('__Host-logistica'));
  expect((await cliente.logout()).status()).toBe(204);
  expect((await cliente.get('/api/auth/me')).status()).toBe(401);

  const atacante = await ClienteHttp.crear(guardias, copia);
  test.fail(marcarHallazgo, 'H08: la cookie sigue sirviendo después del logout.');
  expect((await atacante.get('/api/viajes')).status()).toBe(401);
});

test('sin fijación de sesión: la cookie cambia al iniciar sesión y una impuesta antes no sirve', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const revisor = usuario('revisor', 2);
  const impuesta = 'CfDJ8' + randomUUID().replace(/-/g, '');
  const cliente = await ClienteHttp.crear(guardias, [{ name: COOKIE_SESION, value: impuesta }]);
  expect((await cliente.get('/api/auth/me')).status()).toBe(401);

  expect((await cliente.login(revisor.email, revisor.password)).status()).toBe(200);
  const intermedia = await cliente.cookie('__Host-logistica-2fa');
  expect((await cliente.login2fa(await codigoTotp(revisor.claveTotp, api))).status()).toBe(200);
  const sesion = await cliente.cookie(COOKIE_SESION);
  expect(sesion).toBeTruthy();
  expect(sesion).not.toBe(impuesta);
  expect(sesion).not.toBe(intermedia);
  expect(await cliente.cookie('__Host-logistica-2fa'), 'la cookie intermedia se borra').toBeFalsy();

  // La impuesta sigue sin servir, y otra sesión del mismo usuario recibe otra cookie.
  const conImpuesta = await ClienteHttp.crear(guardias, [{ name: COOKIE_SESION, value: impuesta }]);
  expect((await conImpuesta.get('/api/auth/me')).status()).toBe(401);
  const otra = await ClienteHttp.crear(guardias);
  expect((await otra.login(revisor.email, revisor.password)).status()).toBe(200);
  expect((await otra.loginRecuperacion(revisor.codigosRecuperacion[0]!)).status()).toBe(200);
  expect(await otra.cookie(COOKIE_SESION)).not.toBe(sesion);
});

test('H09 · un usuario desactivado pierde su sesión abierta en la siguiente petición', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  // H09: desactivar cambia el security stamp, pero la cookie solo se revalida cada
  // Seguridad:IntervaloValidacionSesion (5 min por defecto, como en producción): mientras tanto la
  // sesión abierta sigue funcionando.
  const revisor = usuario('revisor');
  const sesionRevisor = await sesionApi(guardias, revisor, api, 'recuperacion');
  expect((await sesionRevisor.get('/api/viajes')).status()).toBe(200);

  const admin = await sesionApi(guardias, usuario('administrador', 2), api, 'recuperacion');
  expect((await admin.enviar('PUT', `/api/usuarios/${revisor.id}/estado`, { activo: false })).status()).toBe(200);

  try {
    test.fail(marcarHallazgo, 'H09: la sesión sigue hasta 5 minutos después de desactivar.');
    expect((await sesionRevisor.get('/api/viajes')).status()).toBe(401);
  } finally {
    await admin.enviar('PUT', `/api/usuarios/${revisor.id}/estado`, { activo: true });
  }
});

test('un usuario desactivado pierde su sesión a más tardar en el intervalo de validación (5 min)', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const revisor = usuario('revisor', 1);
  const sesionRevisor = await sesionApi(guardias, revisor, api, 'recuperacion');
  const admin = await sesionApi(guardias, usuario('administrador', 3), api, 'recuperacion');
  expect((await admin.enviar('PUT', `/api/usuarios/${revisor.id}/estado`, { activo: false })).status()).toBe(200);

  await api.avanzarReloj('00:05:30');
  expect((await sesionRevisor.get('/api/viajes')).status()).toBe(401);
  expect((await admin.get('/api/viajes')).status(), 'la sesión del administrador sigue').toBe(200);
  expect((await admin.enviar('PUT', `/api/usuarios/${revisor.id}/estado`, { activo: true })).status()).toBe(200);
});
