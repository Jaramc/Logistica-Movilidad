import { spawnSync } from 'node:child_process';
import { join } from 'node:path';
import { RAIZ_E2E } from './entorno';

/**
 * Reinicia solo el backend E2E (e2e/backend.sh). Con limitesProduccion, el login queda con los
 * límites de producción (5 por minuto por IP y por usuario). Borra lo que vive en memoria: el falso
 * de SharePoint, el reloj adelantado y los contadores de peticiones; la base y las sesiones quedan.
 */
export function reiniciarBackend(opciones: { limitesProduccion?: boolean } = {}): void {
  const argumentos = [join(RAIZ_E2E, 'backend.sh'), 'reiniciar'];
  if (opciones.limitesProduccion) argumentos.push('--limites-produccion');
  const r = spawnSync('bash', argumentos, { encoding: 'utf8' });
  if (r.status !== 0) throw new Error(`e2e/backend.sh reiniciar falló:\n${r.stdout}\n${r.stderr}`);
}
