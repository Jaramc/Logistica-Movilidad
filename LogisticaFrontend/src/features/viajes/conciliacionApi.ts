import { apiClient } from '../../api/client';
import { conClave } from '../../api/idempotencia';

export interface CategoriaConciliacion {
  categoria: string;
  declarado: number;
  soportado: number;
  porRegla: number;
  diferencia: number;
  justificado: number;
  /** Lo que falta cubrir en la categoría: el tope de una justificación nueva. */
  porJustificar: number;
}

export interface JustificacionSinSoporte {
  id: number;
  categoria: string;
  valor: number;
  texto: string;
  creadaPorUsuarioId: string | null;
  creadaEn: string;
  vigente: boolean;
  anuladaEn: string | null;
  anuladaPorUsuarioId: string | null;
  motivoAnulacion: string | null;
}

export interface Conciliacion {
  viajeId: number;
  modoLiquidacion: 'Planilla' | 'Soportes';
  categorias: CategoriaConciliacion[];
  totalDeclarado: number;
  totalSoportado: number;
  porcentaje: number;
  totalJustificado: number;
  calculado: number;
  totalTraslados: number;
  saldoViajeCalculado: number;
  totalGastosEscrito: number | null;
  saldoNuevoDeclarado: number | null;
  justificaciones: JustificacionSinSoporte[];
}

export const obtenerConciliacion = (viajeId: number) => apiClient<Conciliacion>(`/api/viajes/${viajeId}/conciliacion`);

export const justificarSinSoporte = (viajeId: number, datos: { categoria: string; valor: number; texto: string }, clave: string) =>
  apiClient<Conciliacion>(`/api/viajes/${viajeId}/justificaciones`, { method: 'POST', body: datos, headers: conClave(clave) });

export const anularJustificacion = (viajeId: number, justificacionId: number, motivo: string) =>
  apiClient<Conciliacion>(`/api/viajes/${viajeId}/justificaciones/${justificacionId}/anular`, { method: 'POST', body: { motivo } });
