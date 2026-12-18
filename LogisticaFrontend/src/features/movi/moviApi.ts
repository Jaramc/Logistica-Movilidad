import { apiClient } from '../../api/client';
import { conClave } from '../../api/idempotencia';

export const MAXIMO_CARACTERES = 1000;
export const MAXIMO_MENSAJES = 20;
export const ENCABEZADO_TARJETA = 'X-Movi-Tarjeta';

export interface MensajeMovi {
  rol: 'usuario' | 'movi';
  texto: string;
}

/** Acción que Movi preparó. Solo se ejecuta si la persona pulsa Confirmar. */
export interface TarjetaMovi {
  id: string;
  titulo: string;
  detalle: string[];
  metodo: string;
  ruta: string;
  cuerpo: Record<string, unknown>;
  idempotente: boolean;
}

export interface RespuestaMovi {
  texto: string;
  tarjetas: TarjetaMovi[];
}

export const estadoMovi = () => apiClient<{ disponible: boolean }>('/api/movi/estado');

/** Manda los últimos mensajes (el servidor acepta hasta 20). */
export const conversar = (mensajes: MensajeMovi[]) =>
  apiClient<RespuestaMovi>('/api/movi/mensajes', {
    method: 'POST',
    body: { mensajes: mensajes.slice(-MAXIMO_MENSAJES) },
    timeoutMs: 60_000,
  });

/**
 * Confirma una tarjeta: va al mismo endpoint y con las mismas validaciones que la pantalla normal. El
 * encabezado solo sirve para que la auditoría la anote "con ayuda de Movi".
 */
export const confirmarTarjeta = (tarjeta: TarjetaMovi) =>
  apiClient<{ id?: number } | null>(tarjeta.ruta, {
    method: tarjeta.metodo,
    body: tarjeta.cuerpo,
    headers: { [ENCABEZADO_TARJETA]: tarjeta.id, ...(tarjeta.idempotente ? conClave(tarjeta.id) : {}) },
  });
