import { pedir, pedirJson, renovarTokenCsrf } from './clienteConductor';

export interface SesionConductor {
  nombre: string;
  codigo: string;
  requiereCambioClave: boolean;
  requiereConsentimiento: boolean;
}

export interface Consentimiento {
  version: string;
  texto: string;
  aceptado: boolean;
  aceptadoEn: string | null;
}

export interface Perfil {
  nombre: string;
  codigo: string;
  saldo: number;
  saldoTexto: string;
  consentimientoAceptado: boolean;
  versionConsentimiento: string | null;
  consentimientoAceptadoEn: string | null;
}

export interface Vehiculo {
  placa: string;
  tipo: string;
}

export type EstadoViaje = 'Abierto' | 'EnRevision' | 'Aprobado';

export interface ViajeResumen {
  id: number;
  placa: string;
  origen: string;
  destino: string;
  cliente: string;
  fechaInicio: string;
  fechaFin: string | null;
  estado: EstadoViaje;
  flete: number;
  anticipo: number | null;
  soportes: number;
  totalDeclarado: number;
  totalAceptado: number;
  abiertoPorLaOficina: boolean;
}

export type EstadoSoporte = 'Recibido' | 'EnRevision' | 'Aprobado' | 'Rechazado';

export interface Soporte {
  id: number;
  tipo: string;
  categoria: string | null;
  valorDeclarado: number;
  valorAceptado: number | null;
  estado: EstadoSoporte;
  motivo: string | null;
  proveedor: string | null;
  recibidoEn: string;
  /** App (lo mandó desde la app), Oficina (lo cargó la oficina) o SharePoint (la app antigua). */
  canal: 'App' | 'Oficina' | 'SharePoint';
}

export interface ViajeDetalle extends Omit<ViajeResumen, 'soportes' | 'totalDeclarado' | 'totalAceptado'> {
  manifiesto: string | null;
  mensaje: string;
  traslados: string[];
  soportes: Soporte[];
  puedeAgregarSoportes: boolean;
  puedeCerrar: boolean;
  tieneLiquidacion: boolean;
}

export interface Pagina<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface Reporte {
  id: number;
  tipo: string;
  viajeId: number | null;
  valor: number | null;
  fecha: string | null;
  nota: string | null;
  estado: 'Pendiente' | 'Atendido';
  respuesta: string | null;
  creadoEn: string;
}

export interface AbrirViaje {
  placa: string;
  origen: string;
  destino: string;
  cliente: string;
  flete: number;
  anticipo: number | null;
  manifiesto: string | null;
}

export const conductorApi = {
  sesion: () => pedirJson<SesionConductor>('/api/conductor/auth/sesion'),
  ingresar: async (cedula: string, clave: string) => {
    await renovarTokenCsrf();
    return pedirJson<SesionConductor>('/api/conductor/auth/ingresar', { method: 'POST', body: { cedula, clave } });
  },
  cambiarClave: (claveNueva: string, claveActual?: string) =>
    pedirJson<SesionConductor>('/api/conductor/auth/cambiar-clave', { method: 'POST', body: { claveNueva, claveActual } }),
  salir: () => pedir('/api/conductor/auth/salir', { method: 'POST' }),
  consentimiento: () => pedirJson<Consentimiento>('/api/conductor/auth/consentimiento'),
  aceptarConsentimiento: (version: string) =>
    pedirJson<Consentimiento>('/api/conductor/auth/consentimiento', { method: 'POST', body: { version } }),
  perfil: () => pedirJson<Perfil>('/api/conductor/perfil'),
  vehiculos: () => pedirJson<Vehiculo[]>('/api/conductor/vehiculos'),
  viajes: (pagina = 1) => pedirJson<Pagina<ViajeResumen>>(`/api/conductor/viajes?pagina=${pagina}`),
  viaje: (id: number) => pedirJson<ViajeDetalle>(`/api/conductor/viajes/${id}`),
  abrirViaje: (datos: AbrirViaje, claveIdempotencia: string) =>
    pedirJson<ViajeDetalle>('/api/conductor/viajes', {
      method: 'POST', body: { ...datos }, headers: { 'Idempotency-Key': claveIdempotencia },
    }),
  cerrarViaje: (id: number) => pedirJson<ViajeDetalle>(`/api/conductor/viajes/${id}/cerrar`, { method: 'POST', body: {} }),
  reportes: () => pedirJson<Reporte[]>('/api/conductor/reportes'),
  liquidacion: async (id: number) => (await pedir(`/api/conductor/viajes/${id}/liquidacion.pdf`)).blob(),
};
