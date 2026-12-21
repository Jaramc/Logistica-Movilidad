import { randomUUID } from 'node:crypto';
import { test, expect } from '../../soporte/fixtures';
import type { UsuarioSembrado } from '../../soporte/apiE2E';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { codigoTotp } from '../../soporte/totp';
import { PERMISOS_ESPERADOS, type Acceso } from '../../permisos.esperados';

/**
 * Bloque 5: matriz de permisos. Cada endpoint del OpenAPI, con cada rol, comparado con
 * e2e/permisos.esperados.ts. Se usan ids que no existen (999999, un GUID nuevo) para no modificar
 * datos: un rol con permiso recibe 400/404/409/422; uno sin permiso, 403; sin sesión, 401. Las reglas
 * que dependen de los datos se prueban en permisos-datos.spec.ts.
 */

type RolMatriz = 'anonimo' | 'consulta' | 'revisor' | 'administrador';
const ROLES: RolMatriz[] = ['anonimo', 'consulta', 'revisor', 'administrador'];

const PERMITIDOS: Record<Acceso, RolMatriz[]> = {
  publico: ['anonimo', 'consulta', 'revisor', 'administrador'],
  sesion: ['consulta', 'revisor', 'administrador'],
  lectura: ['consulta', 'revisor', 'administrador'],
  revision: ['revisor', 'administrador'],
  admin: ['administrador'],
  propio: [],
  conductor: [],
};

/** Cambian la sesión de quien los llama: se prueban al final, aparte. */
const QUE_CAMBIAN_LA_SESION = new Set(['POST /api/auth/logout', 'POST /api/auth/login', 'POST /api/auth/login-2fa', 'POST /api/auth/login-recuperacion']);

function rutaConIds(plantilla: string): string {
  return plantilla.replace(/\{(\w+)\}/g, () => (plantilla.startsWith('/api/usuarios/') ? randomUUID() : '999999'));
}

test('cada endpoint responde a cada rol como dice permisos.esperados.ts', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const documento = await api.openapi();
  const operaciones = Object.entries(documento.paths).flatMap(([ruta, ops]) => Object.keys(ops).map((m) => `${m.toUpperCase()} ${ruta}`));

  // La tabla cubre exactamente la API.
  expect(operaciones.filter((o) => !(o in PERMISOS_ESPERADOS)), 'endpoints sin fila en permisos.esperados.ts').toEqual([]);
  expect(Object.keys(PERMISOS_ESPERADOS).filter((o) => !operaciones.includes(o)), 'filas de endpoints que ya no existen').toEqual([]);

  const sesion = async (u: UsuarioSembrado) => {
    const c = await ClienteHttp.crear(guardias);
    expect((await c.login(u.email, u.password)).status()).toBe(200);
    expect((await c.login2fa(await codigoTotp(u.claveTotp, api))).status()).toBe(200);
    return c;
  };
  const clientes: Record<RolMatriz, ClienteHttp> = {
    anonimo: await ClienteHttp.crear(guardias),
    consulta: await sesion(usuario('consulta')),
    revisor: await sesion(usuario('revisor')),
    administrador: await sesion(usuario('administrador')),
  };

  const planilla = await api.archivo('planilla_01.jpg');
  const diferencias: string[] = [];
  for (const operacion of operaciones) {
    if (QUE_CAMBIAN_LA_SESION.has(operacion)) continue;
    const [metodo, plantilla] = operacion.split(' ') as [string, string];
    const ruta = rutaConIds(plantilla);
    const permitidos = PERMITIDOS[PERMISOS_ESPERADOS[operacion]!];
    for (const rol of ROLES) {
      const c = clientes[rol];
      const r = metodo === 'GET'
        ? await c.get(ruta)
        : plantilla === '/api/Planillas/extraer'
          // Con otro Content-Type la ruta ni se elige (415) y no se llega a la autorización. Una
          // planilla que el falso de Azure reconoce: un archivo que Azure rechaza es H11 (ocr.spec.ts).
          ? await c.http.post(ruta, { multipart: { file: { name: 'planilla.jpg', mimeType: 'image/jpeg', buffer: planilla } }, headers: { 'X-XSRF-TOKEN': (await c.cookie('XSRF-TOKEN')) ?? '' } })
          : operacion === 'PUT /api/usuarios/{id}/foto'
            ? await c.http.put(ruta, { multipart: { archivo: { name: 'foto.jpg', mimeType: 'image/jpeg', buffer: planilla.subarray(0, 1000) } }, headers: { 'X-XSRF-TOKEN': (await c.cookie('XSRF-TOKEN')) ?? '' } })
            : await c.enviar(metodo, ruta, {});
      const estado = r.status();
      // En las rutas del conductor la sesión del panel ni se lee: 401 para todos, como sin sesión.
      const esperado = permitidos.includes(rol) ? 'permitido' : rol === 'anonimo' || PERMISOS_ESPERADOS[operacion] === 'conductor' ? '401' : '403';
      const obtenido = estado === 401 ? '401' : estado === 403 ? '403' : 'permitido';
      if (esperado !== obtenido || estado >= 500) diferencias.push(`${operacion} · ${rol}: esperado ${esperado}, obtenido ${estado}`);
    }
  }
  expect(diferencias, 'diferencias con permisos.esperados.ts').toEqual([]);

  // Cerrar sesión: cualquier rol; sin sesión, 401.
  expect((await clientes.anonimo.enviar('POST', '/api/auth/logout')).status()).toBe(401);
  for (const rol of ['consulta', 'revisor', 'administrador'] as const) {
    expect((await clientes[rol].logout()).status(), `logout de ${rol}`).toBe(204);
    expect((await clientes[rol].get('/api/auth/me')).status()).toBe(401);
  }
});
