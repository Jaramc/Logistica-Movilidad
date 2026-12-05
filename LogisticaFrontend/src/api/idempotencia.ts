import { useCallback, useState } from 'react';

/** Encabezado que el backend exige en traslados, pagos, ajustes, saldo inicial y justificaciones (H39). */
export const ENCABEZADO_IDEMPOTENCIA = 'Idempotency-Key';

export const nuevaClaveIdempotencia = (): string => crypto.randomUUID();

/** Encabezados para mandar la clave de un envío. */
export const conClave = (clave: string): Record<string, string> => ({ [ENCABEZADO_IDEMPOTENCIA]: clave });

/**
 * Una clave por formulario (H39): se crea al abrirlo y se conserva en los reintentos del mismo envío,
 * así un doble clic o un reintento tras un corte no registran dos veces. `renovar` la cambia después de
 * un envío que salió bien, por si el mismo formulario se usa para otro registro.
 */
export function useClaveIdempotencia(): [string, () => void] {
  const [clave, setClave] = useState(nuevaClaveIdempotencia);
  const renovar = useCallback(() => setClave(nuevaClaveIdempotencia()), []);
  return [clave, renovar];
}
