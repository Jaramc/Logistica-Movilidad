import { request } from '@playwright/test';
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { ESTADO, RAIZ_E2E, URL_FRONTEND } from './entorno';

async function responde(): Promise<boolean> {
  if (!existsSync(join(ESTADO, 'entorno'))) return false;
  const http = await request.newContext({ ignoreHTTPSErrors: true });
  try {
    const r = await http.get(`${URL_FRONTEND}/api/auth/antiforgery`, { timeout: 5_000 });
    return r.status() === 204;
  } catch {
    return false;
  } finally {
    await http.dispose();
  }
}

function ejecutar(script: 'levantar.sh' | 'bajar.sh'): void {
  const r = spawnSync('bash', [join(RAIZ_E2E, script)], { stdio: 'inherit' });
  if (r.status !== 0) throw new Error(`e2e/${script} terminó con código ${r.status}.`);
}

/**
 * Si el entorno E2E ya está levantado, lo usa y lo deja como estaba. Si no, lo levanta con
 * e2e/levantar.sh y lo apaga al terminar (la función devuelta es la limpieza global).
 */
export default async function preparacionGlobal(): Promise<(() => void) | undefined> {
  if (await responde()) return undefined;
  if (existsSync(join(ESTADO, 'backend.pid'))) ejecutar('bajar.sh'); // quedó a medias
  ejecutar('levantar.sh');
  return () => ejecutar('bajar.sh');
}
