import { apiClient } from '../../api/client';
import type { Semaforo } from './viajesApi';

export type NivelAlerta = 'Amarilla' | 'Roja';
export type EstadoAlerta = 'Abierta' | 'Aceptada' | 'Rechazada' | 'Resuelta';

export interface AlertaViaje {
  id: number;
  viajeId: number;
  soporteId: number | null;
  codigo: string;
  clave: string;
  nivel: NivelAlerta;
  detalle: string;
  estado: EstadoAlerta;
  decididaPor: string | null;
  decididaPorNombre: string | null;
  decididaEn: string | null;
  comentario: string | null;
  creadaEn: string;
  actualizadaEn: string;
  /** xmin: si otra persona la cambió, decidir responde 409. */
  version: number;
}

export interface AlertasViaje {
  viajeId: number;
  semaforo: Semaforo;
  alertasAbiertas: number;
  alertas: AlertaViaje[];
}

export const listarAlertas = (viajeId: number) => apiClient<AlertasViaje>(`/api/viajes/${viajeId}/alertas`);

export const decidirAlerta = (viajeId: number, alertaId: number, datos: { decision: 'Aceptar' | 'Rechazar'; comentario: string; version: number }) =>
  apiClient<AlertasViaje>(`/api/viajes/${viajeId}/alertas/${alertaId}/decidir`, { method: 'POST', body: datos });

/** Nombre corto de cada código, para leer la lista sin abrir el detalle. */
export const NOMBRE_ALERTA: Record<string, string> = {
  A01: 'Diferencia en una categoría',
  A02: 'Total de gastos distinto',
  A03: 'Saldo nuevo distinto',
  A04: 'Soporte duplicado',
  A05: 'Foto casi idéntica',
  A06: 'Fecha fuera del viaje',
  A07: 'Factura a nombre de otro',
  A08: 'QR distinto de lo impreso',
  A09: 'DV del NIT inválido',
  A12: 'Recibo sin datos de quien cobra',
  A13: 'Pendiente sin pago',
  A14: 'Porcentaje distinto de la regla',
  A15: 'Soporte después de aprobar',
  A16: 'Valor distinto del leído',
  A17: 'Lectura fallida',
};
