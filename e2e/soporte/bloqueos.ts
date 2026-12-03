import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';

/**
 * Bloqueos en la base E2E (contenedor logistica_postgres_e2e; en el CI, el del servicio) para ordenar dos peticiones simultáneas
 * sin depender del azar: se retiene un bloqueo, una petición queda esperando a la mitad, otra pasa y se suelta.
 */

const CONTENEDOR = process.env.E2E_CONTENEDOR_POSTGRES || 'logistica_postgres_e2e';
const PSQL = ['exec', '-i', CONTENEDOR, 'psql', '-U', 'e2e', '-d', 'logistica_e2e', '-v', 'ON_ERROR_STOP=1', '-qAt'];

export function consultar(sql: string): string {
  return execFileSync('docker', [...PSQL, '-c', sql], { encoding: 'utf8' }).trim();
}

/** Abre una transacción que ejecuta `sql` (LOCK TABLE…, SELECT … FOR…) y devuelve cómo soltarla (con otra sentencia antes, si hace falta). */
export async function retener(sql: string): Promise<(antes?: string) => Promise<void>> {
  const psql = spawn('docker', PSQL, { stdio: ['pipe', 'pipe', 'inherit'] });
  const cierre = once(psql, 'close');
  const listo = new Promise<void>((resolver, rechazar) => {
    let salida = '';
    psql.stdout.on('data', (d: Buffer) => { salida += d.toString(); if (salida.includes('RETENIDO')) resolver(); });
    psql.once('close', () => rechazar(new Error(`psql terminó sin retener: ${sql}`)));
  });
  // Si la prueba muere, el bloqueo se suelta solo.
  psql.stdin.write(`SET idle_in_transaction_session_timeout = '20s'; SET lock_timeout = '5s'; SET deadlock_timeout = '10s';\nBEGIN;\n${sql};\nSELECT 'RETENIDO';\n`);
  await listo;
  let soltado = false;
  return async (antes = '') => {
    if (soltado) return;
    soltado = true;
    psql.stdin.end(`${antes ? `${antes};\n` : ''}COMMIT;\n`);
    await cierre;
  };
}

/** Espera a que `cuantas` conexiones del backend estén detenidas en un bloqueo. */
export async function esperarDetenidas(cuantas = 1): Promise<void> {
  const limite = Date.now() + 8_000;
  while (Number(consultar("SELECT count(*) FROM pg_stat_activity WHERE datname = 'logistica_e2e' AND wait_event_type = 'Lock'")) < cuantas) {
    if (Date.now() > limite) throw new Error(`No hay ${cuantas} peticiones detenidas en un bloqueo.`);
    await new Promise((r) => setTimeout(r, 50));
  }
}
