import { apiClient } from '../../api/client';

export interface RegistroAuditoria {
  id: number;
  fechaUtc: string;
  usuarioId: string | null;
  usuarioEmail: string | null;
  usuarioNombre?: string | null;
  usuarioFoto?: string | null;
  accion: string;
  entidad: string | null;
  entidadId: string | null;
  ip: string | null;
  detalle: string | null;
  exito: boolean;
}

export interface Pagina<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export const ACCIONES = [
  'LoginExitoso', 'LoginFallido', 'CuentaBloqueada', 'SegundoFactorExitoso', 'SegundoFactorFallido', 'SegundoFactorOmitido',
  'EquipoOlvidado', 'Logout', 'FotoPerfilCambiada', 'FotoPerfilQuitada',
  'CambioPassword', 'DosFactoresConfigurado', 'DosFactoresReiniciado', 'CodigosRecuperacionRegenerados',
  'UsuarioCreado', 'PasswordTemporalRegenerada', 'RolCambiado', 'UsuarioDesactivado', 'UsuarioActivado', 'PlanillaGuardada', 'ConsolidadoDescargado',
];

/** Un elemento concreto, p. ej. { entidad: 'Viajes', entidadId: '12' } para el elemento 12 de esa lista de SharePoint. */
export interface FiltroEntidad {
  entidad: string;
  entidadId: string;
}

export function obtenerAuditoria(pagina: number, accion: string, filtro?: FiltroEntidad | null): Promise<Pagina<RegistroAuditoria>> {
  const params = new URLSearchParams({ pagina: String(pagina), tamano: '50' });
  if (accion) params.set('accion', accion);
  if (filtro) {
    params.set('entidad', filtro.entidad);
    params.set('entidadId', filtro.entidadId);
  }
  return apiClient<Pagina<RegistroAuditoria>>(`/api/auditoria?${params.toString()}`);
}
