import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

/** Carpeta e2e/ (este archivo está en e2e/soporte/). */
export const RAIZ_E2E = join(dirname(fileURLToPath(import.meta.url)), '..');
export const ESTADO = join(RAIZ_E2E, '.estado');
const ARCHIVO_ENTORNO = join(ESTADO, 'entorno');

/** URL del frontend del entorno E2E. Fija: la configuración la necesita antes de levantarlo. */
export const URL_FRONTEND = 'https://localhost:4173';

export interface EntornoE2E {
  secreto: string;
  urlFrontend: string;
  urlBackend: string;
}

/** Lee lo que dejó e2e/levantar.sh. Se lee cada vez: el secreto cambia en cada corrida. */
export function leerEntorno(): EntornoE2E {
  if (!existsSync(ARCHIVO_ENTORNO)) {
    throw new Error('No hay entorno E2E levantado: ejecute e2e/levantar.sh (o npm run e2e, que lo levanta).');
  }
  const valores = Object.fromEntries(
    readFileSync(ARCHIVO_ENTORNO, 'utf8')
      .split('\n')
      .filter((l) => l.includes('='))
      .map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]),
  );
  const secreto = valores.LOGISTICA_E2E_SECRETO;
  if (!secreto) throw new Error('e2e/.estado/entorno no tiene LOGISTICA_E2E_SECRETO.');
  const urlFrontend = valores.E2E_URL_FRONTEND ?? URL_FRONTEND;
  const urlBackend = valores.E2E_URL_BACKEND ?? 'http://127.0.0.1:5199';
  for (const url of [urlFrontend, urlBackend]) {
    const host = new URL(url).hostname;
    if (!['localhost', '127.0.0.1', '[::1]'].includes(host)) {
      throw new Error(`Las pruebas E2E solo corren contra localhost; ${url} no lo es.`);
    }
  }
  return { secreto, urlFrontend, urlBackend };
}
