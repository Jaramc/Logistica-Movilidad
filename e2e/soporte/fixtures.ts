import {
  test as base, expect, type Browser, type BrowserContext, type BrowserContextOptions, type Page, type TestInfo,
} from '@playwright/test';
import { createHash } from 'node:crypto';
import { mkdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { ApiE2E, type Rol, type Semilla, type UsuarioSembrado } from './apiE2E';
import { Conductor } from './conductor';
import { ESTADO } from './entorno';
import { Guardias } from './guardias';
import { iniciarSesionPorInterfaz } from './sesion';

export type RolPrueba = 'anonimo' | 'consulta' | 'revisor' | 'administrador';

const ROL_BACKEND: Record<Exclude<RolPrueba, 'anonimo'>, Rol> = {
  consulta: 'Consulta',
  revisor: 'Revisor',
  administrador: 'Administrador',
};

/**
 * Estado del archivo de pruebas en curso. Con un solo worker los archivos corren uno tras otro: al
 * empezar un archivo nuevo (o el mismo en otro proyecto) se reinicia la base con la semilla mínima
 * y se descartan las sesiones guardadas. Si el worker se reinicia tras un fallo, se vuelve a sembrar.
 */
let archivoActual: { clave: string; semilla: Semilla; sesiones: Map<string, string> } | undefined;

interface Opciones {
  /** Sesión de la página principal (`page`). Se elige con test.use({ rol: 'revisor' }). */
  rol: RolPrueba;
  /**
   * true: la base se reinicia antes de cada prueba (no solo de cada archivo). Para archivos cuyas
   * pruebas dejarían estado que choca con la siguiente (viajes abiertos, cuentas bloqueadas…).
   */
  semillaPorPrueba: boolean;
}

interface Fixtures {
  semilla: Semilla;
  guardias: Guardias;
  /** Usuario sembrado del rol; indice 1 = el segundo administrador. */
  usuario: (rol: Exclude<RolPrueba, 'anonimo'>, indice?: number) => UsuarioSembrado;
  /** Conductor n (1 a 3) de la semilla, actuando sobre el falso de SharePoint. */
  conductor: (n: 1 | 2 | 3) => Conductor;
  /** Otra página con sesión de otro rol (o del mismo, en otro contexto): dos personas a la vez. */
  abrirSesion: (rol: RolPrueba, indice?: number) => Promise<Page>;
  /** Descarta las sesiones guardadas (después de cerrar sesión o de adelantar el reloj). */
  olvidarSesiones: () => void;
}

interface FixturesWorker {
  api: ApiE2E;
}

function opcionesContexto(info: TestInfo, storageState?: string): BrowserContextOptions {
  const u = info.project.use;
  return {
    baseURL: u.baseURL,
    viewport: u.viewport,
    ignoreHTTPSErrors: u.ignoreHTTPSErrors,
    locale: u.locale,
    timezoneId: u.timezoneId,
    userAgent: u.userAgent,
    deviceScaleFactor: u.deviceScaleFactor,
    storageState,
  };
}

/** Ruta del storageState del rol en el archivo actual; inicia sesión por la interfaz la primera vez. */
async function estadoDeSesion(
  browser: Browser, api: ApiE2E, semilla: Semilla, info: TestInfo, rol: Exclude<RolPrueba, 'anonimo'>, indice: number,
): Promise<string> {
  const estado = archivoActual!;
  const clave = `${rol}-${indice}`;
  const guardado = estado.sesiones.get(clave);
  if (guardado) return guardado;

  const usuario = semilla.usuarios.filter((u) => u.rol === ROL_BACKEND[rol])[indice];
  if (!usuario) throw new Error(`La semilla no tiene ${rol} número ${indice + 1}.`);

  const carpeta = join(ESTADO, 'sesiones');
  mkdirSync(carpeta, { recursive: true });
  const ruta = join(carpeta, `${createHash('sha256').update(estado.clave).digest('hex').slice(0, 16)}-${clave}.json`);
  const contexto = await browser.newContext(opcionesContexto(info));
  try {
    const pagina = await contexto.newPage();
    const guardias = new Guardias();
    guardias.vigilarPagina(pagina, `inicio de sesión ${rol}`);
    await iniciarSesionPorInterfaz(pagina, usuario, api);
    expect(guardias.problemas, 'Problemas durante el inicio de sesión').toEqual([]);
    await contexto.storageState({ path: ruta });
  } finally {
    await contexto.close();
  }
  estado.sesiones.set(clave, ruta);
  return ruta;
}

export const test = base.extend<Opciones & Fixtures, FixturesWorker>({
  rol: ['anonimo', { option: true }],
  semillaPorPrueba: [false, { option: true }],

  api: [
    async ({}, use) => {
      const api = await ApiE2E.crear();
      await use(api);
      await api.cerrar();
    },
    { scope: 'worker' },
  ],

  semilla: [
    async ({ api, semillaPorPrueba }, use, info) => {
      const clave = `${info.project.name}|${info.file}${semillaPorPrueba ? `|${info.testId}|${info.retry}` : ''}`;
      if (archivoActual?.clave !== clave) {
        if (archivoActual) for (const ruta of archivoActual.sesiones.values()) rmSync(ruta, { force: true });
        archivoActual = { clave, semilla: await api.reiniciar('minima'), sesiones: new Map() };
      }
      await use(archivoActual.semilla);
    },
    { auto: true },
  ],

  storageState: async ({ rol, semilla, api, browser }, use, info) => {
    await use(rol === 'anonimo' ? undefined : await estadoDeSesion(browser, api, semilla, info, rol, 0));
  },

  guardias: [
    async ({ context }, use) => {
      const guardias = new Guardias();
      guardias.vigilarContexto(context, 'principal');
      await use(guardias);
      expect(guardias.pendientes(), 'Dialogs, errores de consola o 5xx durante la prueba').toEqual([]);
    },
    { auto: true },
  ],

  usuario: async ({ semilla }, use) => {
    await use((rol, indice = 0) => {
      const u = semilla.usuarios.filter((x) => x.rol === ROL_BACKEND[rol])[indice];
      if (!u) throw new Error(`La semilla no tiene ${rol} número ${indice + 1}.`);
      return u;
    });
  },

  conductor: async ({ api, semilla }, use) => {
    await use((n) => {
      const datos = semilla.conductores[n - 1];
      if (!datos) throw new Error(`La semilla no tiene el conductor ${n}.`);
      return new Conductor(api, datos);
    });
  },

  // Las trazas, capturas y videos de estos contextos los maneja Playwright (opciones trace,
  // screenshot y video del proyecto): se guardan solo si la prueba falla.
  abrirSesion: async ({ browser, api, semilla, guardias }, use, info) => {
    const abiertos: BrowserContext[] = [];
    await use(async (rol, indice = 0) => {
      const estado = rol === 'anonimo' ? undefined : await estadoDeSesion(browser, api, semilla, info, rol, indice);
      const contexto = await browser.newContext(opcionesContexto(info, estado));
      guardias.vigilarContexto(contexto, `${rol}${indice ? indice + 1 : ''}-${abiertos.length + 1}`);
      abiertos.push(contexto);
      return contexto.newPage();
    });
    for (const contexto of abiertos) await contexto.close();
  },

  olvidarSesiones: async ({}, use) => {
    await use(() => {
      if (!archivoActual) return;
      for (const ruta of archivoActual.sesiones.values()) rmSync(ruta, { force: true });
      archivoActual.sesiones.clear();
    });
  },
});

export { expect };
