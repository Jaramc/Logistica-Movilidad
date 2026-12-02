import { generate } from 'otplib';
import type { ApiE2E } from './apiE2E';

const PASO_MS = 30_000;

/** Último paso usado por clave: el backend no acepta dos veces el mismo código (TotpSinReutilizacionProvider). */
const ultimoPaso = new Map<string, number>();

/**
 * Código TOTP de la clave con la hora del servidor (el reloj E2E puede estar adelantado). Si el
 * código del paso actual ya se usó, espera al siguiente paso en vez de reutilizarlo.
 */
export async function codigoTotp(clave: string, api: ApiE2E): Promise<string> {
  const { ahora } = await api.reloj();
  const desfaseMs = new Date(ahora).getTime() - Date.now();
  let instante = Date.now() + desfaseMs;
  let paso = Math.floor(instante / PASO_MS);
  if (ultimoPaso.get(clave) === paso) {
    const espera = (paso + 1) * PASO_MS - instante + 250;
    await new Promise((r) => setTimeout(r, espera));
    instante = Date.now() + desfaseMs;
    paso = Math.floor(instante / PASO_MS);
  }
  ultimoPaso.set(clave, paso);
  return generate({ secret: clave, epoch: Math.floor(instante / 1000) });
}

/** Código TOTP a la hora del servidor más un desplazamiento, sin control de reutilización (ataques). */
export async function codigoTotpEn(clave: string, api: ApiE2E, desplazamientoSegundos = 0): Promise<string> {
  const { ahora } = await api.reloj();
  const instante = new Date(ahora).getTime() + desplazamientoSegundos * 1000;
  // Ese paso queda como usado: el servidor no acepta dos veces el mismo código.
  ultimoPaso.set(clave, Math.max(ultimoPaso.get(clave) ?? 0, Math.floor(instante / PASO_MS)));
  return generate({ secret: clave, epoch: Math.floor(instante / 1000) });
}
