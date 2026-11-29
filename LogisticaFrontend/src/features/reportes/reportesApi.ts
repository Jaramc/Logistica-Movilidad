import { apiClient } from '../../api/client';

export type EstadoReporte = 'Pendiente' | 'Atendido';

export interface ReporteConductor {
  id: number;
  conductorId: number;
  conductorCodigo: string;
  conductorNombre: string;
  viajeId: number | null;
  tipo: 'TrasladoFaltante' | 'Otro';
  valor: number | null;
  fecha: string | null;
  nota: string | null;
  estado: EstadoReporte;
  respuesta: string | null;
  atendidoPor: string | null;
  atendidoEn: string | null;
  creadoEn: string;
  version: number;
}

export const listarReportes = (estado: EstadoReporte | 'Todos' = 'Pendiente') =>
  apiClient<ReporteConductor[]>(`/api/reportes-conductores?estado=${estado}`);

export const responderReporte = (id: number, datos: { respuesta: string; version: number }) =>
  apiClient<ReporteConductor>(`/api/reportes-conductores/${id}/responder`, { method: 'POST', body: datos });

export interface EstadoSincronizacion {
  modo: 'Real' | 'Falso' | 'Deshabilitado';
  mensaje: string | null;
  ultimaEjecucion: string | null;
  ultimoError: string | null;
  publicacionesPendientes: number;
  listas: { lista: string; ultimaEjecucion: string | null; ultimoError: string | null }[];
}

export const obtenerEstadoSincronizacion = () => apiClient<EstadoSincronizacion>('/api/sharepoint/estado');
