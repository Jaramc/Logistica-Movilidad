import { apiClient } from '../../api/client';
import type { Rol } from '../auth/authApi';

export const ROLES: Rol[] = ['Administrador', 'Revisor', 'Consulta'];

export interface Usuario {
  id: string;
  email: string;
  nombreCompleto: string;
  rol: Rol | null;
  activo: boolean;
  tiene2fa: boolean;
  debeCambiarPassword: boolean;
  bloqueado: boolean;
  creadoEn: string;
  ultimoAcceso: string | null;
  /** Aún no configura el 2FA. */
  pendienteActivacion: boolean;
  passwordTemporalExpiraEn: string | null;
  /** La contraseña temporal venció (24 h) o ya se usó: hay que generar otra. */
  passwordTemporalInutilizable: boolean;
  foto?: string | null;
}

export interface UsuarioCreado {
  usuario: Usuario;
  /** Se muestra una sola vez. */
  passwordTemporal: string;
}

export const listarUsuarios = () => apiClient<Usuario[]>('/api/usuarios');

export const crearUsuario = (datos: { email: string; nombreCompleto: string; rol: Rol }) =>
  apiClient<UsuarioCreado>('/api/usuarios', { method: 'POST', body: datos });

export const cambiarRol = (id: string, rol: Rol) =>
  apiClient<Usuario>(`/api/usuarios/${encodeURIComponent(id)}/rol`, { method: 'PUT', body: { rol } });

export const cambiarEstado = (id: string, activo: boolean) =>
  apiClient<Usuario>(`/api/usuarios/${encodeURIComponent(id)}/estado`, { method: 'PUT', body: { activo } });

/** Nueva contraseña temporal (24 h, un solo uso). Se muestra una sola vez. */
export const regenerarPasswordTemporal = (id: string) =>
  apiClient<UsuarioCreado>(`/api/usuarios/${encodeURIComponent(id)}/password-temporal`, { method: 'POST' });

export const reiniciar2fa = (id: string) =>
  apiClient<Usuario>(`/api/usuarios/${encodeURIComponent(id)}/reiniciar-2fa`, { method: 'POST' });

export interface SesionUsuario {
  id: string;
  creadaEn: string;
  ultimoUsoEn: string;
  /** Abreviada: solo la red. */
  ip: string | null;
  agente: string | null;
  esActual: boolean;
}

export const listarSesiones = (id: string) => apiClient<SesionUsuario[]>(`/api/usuarios/${encodeURIComponent(id)}/sesiones`);

export const cerrarSesionDe = (id: string, sesionId: string) =>
  apiClient<void>(`/api/usuarios/${encodeURIComponent(id)}/sesiones/${encodeURIComponent(sesionId)}/cerrar`, { method: 'POST' });

/** Todas, menos la propia con la que se pide. */
export const cerrarSesionesDe = (id: string) =>
  apiClient<void>(`/api/usuarios/${encodeURIComponent(id)}/sesiones/cerrar`, { method: 'POST' });
