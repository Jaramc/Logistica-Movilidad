import { apiClient } from '../../api/client';
import { conClave } from '../../api/idempotencia';

export type EstadoViaje = 'Abierto' | 'EnRevision' | 'Aprobado' | 'Saldado';
export type MedioTraslado = 'Transferencia' | 'Efectivo' | 'Giro';
/** Semáforo de las alertas (fase 3). Siempre se muestra con texto además del color. */
export type Semaforo = 'Verde' | 'Amarillo' | 'Rojo';
export type ModoLiquidacion = 'Planilla' | 'Soportes';

export interface ViajeResumen {
  id: number;
  conductorId: number;
  conductorCodigo: string;
  conductorNombre: string;
  vehiculoId: number;
  placa: string;
  origen: string;
  destino: string;
  cliente: string;
  flete: number;
  fechaInicio: string;
  fechaFin: string | null;
  estado: EstadoViaje;
  saldoViaje: number | null;
  aprobadoEn: string | null;
  semaforo?: Semaforo;
  alertasAbiertas?: number;
}

export interface Traslado {
  id: number;
  fecha: string;
  valor: number;
  medio: MedioTraslado;
  nota: string | null;
  creadoEn: string;
}

export interface ViajeDetalle {
  id: number;
  conductorId: number;
  conductorCodigo: string;
  conductorNombre: string;
  vehiculoId: number;
  placa: string;
  origen: string;
  destino: string;
  cliente: string;
  manifiesto: string | null;
  flete: number;
  fechaInicio: string;
  fechaFin: string | null;
  estado: EstadoViaje;
  saldoViaje: number | null;
  /** Pendiente de la partida de este viaje en la cuenta del conductor; null si aún no se aprueba. */
  pendiente: number | null;
  anticipoTraslados: number;
  planillaId: number | null;
  traslados: Traslado[];
  /** Anticipo que el conductor declaró en la app (informativo). */
  anticipoDeclarado?: number | null;
  /** El viaje se abrió desde la app de los conductores. */
  desdeApp?: boolean;
  /** La planilla llegó de la app y nadie la ha revisado: hay que abrirla en el procesador antes de aprobar. */
  planillaPendiente?: boolean;
  /** Fase 3: Planilla (viajes del panel) o Soportes (viajes de la app). */
  modoLiquidacion?: ModoLiquidacion;
  semaforo?: Semaforo;
  alertasAbiertas?: number;
  /** Por qué un Administrador lo aprobó en rojo. */
  justificacionAprobacion?: string | null;
  /** Aprobado pero sin expediente todavía (se reintenta solo). */
  expedientePendiente?: boolean;
  /** Expedientes generados (uno por cada aprobación). */
  expedientes?: number;
  /** H04: fechas de la planilla a corregir antes de aprobar y diferencia con la fecha de la app. */
  avisosPlanilla?: string[] | null;
  /** Panel: lo abrió la oficina; AppConductor: el conductor desde la app. */
  canalCreacion?: 'Panel' | 'AppConductor';
  /** Se liquida con la planilla pero aún se puede pasar a liquidación con soportes. */
  puedeLiquidarConSoportes?: boolean;
}

export interface Pagina<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface FiltrosViajes {
  estado?: EstadoViaje | '';
  semaforo?: Semaforo | '';
  conductorId?: number;
  placa?: string;
  desde?: string;
  hasta?: string;
}

export const listarViajes = (pagina = 1, tamano = 20, filtros: FiltrosViajes = {}) => {
  const params = new URLSearchParams({ pagina: String(pagina), tamano: String(tamano) });
  for (const [clave, valor] of Object.entries(filtros)) {
    if (valor !== undefined && valor !== '') params.set(clave, String(valor));
  }
  return apiClient<Pagina<ViajeResumen>>(`/api/viajes?${params.toString()}`);
};

export const obtenerViaje = (id: number) => apiClient<ViajeDetalle>(`/api/viajes/${id}`);

export const abrirViaje = (datos: {
  conductorId: number;
  vehiculoId: number;
  origen: string;
  destino: string;
  cliente: string;
  manifiesto?: string | null;
  flete: number;
  fechaInicio: string;
  modoLiquidacion?: ModoLiquidacion;
  /** Anticipo que la oficina le giró al conductor al salir: queda como traslado. */
  anticipo?: number | null;
  medioAnticipo?: MedioTraslado | null;
}) => apiClient<ViajeDetalle>('/api/viajes', { method: 'POST', body: datos });

export const liquidarConSoportes = (viajeId: number, motivo?: string | null) =>
  apiClient<ViajeDetalle>(`/api/viajes/${viajeId}/liquidar-con-soportes`, { method: 'POST', body: { motivo: motivo ?? null } });

export const registrarTraslado = (viajeId: number, datos: { fecha: string; valor: number; medio: MedioTraslado; nota?: string | null }, clave: string) =>
  apiClient<Traslado>(`/api/viajes/${viajeId}/traslados`, { method: 'POST', body: datos, headers: conClave(clave) });

export interface AprobarViajeRespuesta {
  viaje: ViajeDetalle;
  advertencias?: string[] | null;
}

/** En modo Soportes, si el viaje está en rojo, un Administrador debe enviar la justificación. */
export const aprobarViaje = (viajeId: number, justificacion?: string) =>
  apiClient<AprobarViajeRespuesta>(`/api/viajes/${viajeId}/aprobar`, {
    method: 'POST',
    body: justificacion ? { justificacion } : undefined,
  });

export const reabrirViaje = (viajeId: number, motivo: string) =>
  apiClient<ViajeDetalle>(`/api/viajes/${viajeId}/reabrir`, { method: 'POST', body: { motivo } });
