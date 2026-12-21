import { API_BASE_URL, apiClient, CSRF_HEADER, leerTokenCsrf, renovarTokenCsrf } from '../../api/client';
import { ENCABEZADO_IDEMPOTENCIA } from '../../api/idempotencia';
import { ApiError } from '../../api/types';

export type EstadoSoporte = 'Recibido' | 'Leido' | 'Aceptado' | 'Rechazado';
export type TipoSoporte = 'FacturaElectronica' | 'TiquetePeaje' | 'ReciboPOS' | 'ReciboInformal';
export type OrigenSoporte = 'AppConductor' | 'CargadoPorOficina';
export type CanalRecepcion = 'WhatsApp' | 'Correspondencia' | 'Correo' | 'Otro';
/** Código de la alerta del soporte (fase 3): las marcas de la fase 2 ahora son alertas. */
export type TipoMarca = string;

export interface ArchivoSoporte {
  id: number;
  nombreArchivo: string;
  contentType: string;
  tamanoBytes: number;
  /** Ruta relativa del endpoint que sirve el archivo (misma origen, con la cookie de sesión). */
  url: string;
  /** false si se agregó después de que el conductor editó el soporte. */
  original: boolean;
}

export interface MarcaSoporte {
  tipo: TipoMarca;
  detalle: string;
}

export interface Soporte {
  id: number;
  viajeId: number;
  tipo: TipoSoporte;
  valorConductor: number;
  categoriaConductor: string | null;
  nota: string | null;
  nombreVendedor: string | null;
  documentoVendedor: string | null;
  celularVendedor: string | null;
  capturadoEn: string | null;
  recibidoEn: string;
  estado: EstadoSoporte;
  valorLeido: number | null;
  nitProveedor: string | null;
  dvProveedor: string | null;
  nombreProveedor: string | null;
  cufe: string | null;
  fechaFactura: string | null;
  numeroFactura: string | null;
  fuenteLectura: 'Ninguna' | 'QR' | 'Azure';
  confianzaLectura: number | null;
  valorAceptado: number | null;
  justificacionAceptacion: string | null;
  aceptadoPor: string | null;
  aceptadoEn: string | null;
  motivoRechazo: string | null;
  rechazadoPor: string | null;
  rechazadoEn: string | null;
  editadoDespuesDeEnviar: boolean;
  /** Editado con el viaje ya aprobado: los archivos nuevos son solo evidencia. */
  editadoTrasAprobacion?: boolean;
  /** xmin: se devuelve al aceptar o rechazar para detectar cambios de otra persona (409). */
  version: number;
  archivos: ArchivoSoporte[];
  marcas: MarcaSoporte[];
  /** Lo envió el conductor desde la app o lo cargó la oficina. */
  origen?: OrigenSoporte;
  /** Por dónde llegó: la app web del conductor, la oficina o SharePoint (la app antigua de Power Apps). */
  canal?: CanalSoporte;
  canalRecepcion?: CanalRecepcion | null;
  cargadoPor?: string | null;
  cargadoEn?: string | null;
  notaCarga?: string | null;
  fechaAproximada?: string | null;
  /** Lo cargó quien está viendo: no puede aceptarlo (separación de funciones). */
  cargadoPorUsted?: boolean;
  /** Sigue sin leer y quien ve lo cargó (o es Administrador): puede corregirlo o borrarlo. */
  puedeCorregirCarga?: boolean;
}

export interface SoportesViaje {
  soportes: Soporte[];
  totalAceptado: number;
  totalPlanilla: number | null;
  fotosPlanilla: ArchivoSoporte[];
  /** La empresa permite que quien cargó un soporte lo acepte, con una justificación escrita. */
  permitirAprobarLoCargado?: boolean;
}

export const listarSoportesViaje = (viajeId: number) => apiClient<SoportesViaje>(`/api/viajes/${viajeId}/soportes`);

export const aceptarSoporte = (
  id: number,
  datos: { valorAceptado?: number | null; justificacion?: string | null; version: number; justificacionCargaPropia?: string | null },
) =>
  apiClient<Soporte>(`/api/soportes/${id}/aceptar`, { method: 'POST', body: datos });

export const rechazarSoporte = (id: number, datos: { motivo: string; version: number }) =>
  apiClient<Soporte>(`/api/soportes/${id}/rechazar`, { method: 'POST', body: datos });

export const NOMBRE_TIPO: Record<TipoSoporte, string> = {
  FacturaElectronica: 'Factura electrónica',
  TiquetePeaje: 'Tiquete de peaje',
  ReciboPOS: 'Recibo POS',
  ReciboInformal: 'Recibo informal',
};

/** Nombre corto de las alertas que se ligan a un soporte. Las demás muestran el código. */
export const NOMBRE_MARCA: Record<string, string> = {
  A04: 'Soporte duplicado',
  A05: 'Foto casi idéntica',
  A06: 'Fecha fuera del viaje',
  A07: 'Factura a nombre de otro',
  A08: 'QR distinto de lo impreso',
  A09: 'DV del NIT inválido',
  A12: 'Recibo sin datos de quien cobra',
  A16: 'Valor distinto',
  A17: 'Lectura fallida',
  A18: 'Cargado por la oficina',
};

export type CanalSoporte = 'App' | 'Oficina' | 'SharePoint';

export const NOMBRE_CANAL_SOPORTE: Record<CanalSoporte, string> = {
  App: 'App del conductor',
  Oficina: 'Cargado por la oficina',
  SharePoint: 'SharePoint (antiguo)',
};

/** El servidor manda el canal; si no viene (respuesta antigua), se deduce del origen. */
export const canalDe = (s: Pick<Soporte, 'canal' | 'origen'>): CanalSoporte =>
  s.canal ?? (s.origen === 'CargadoPorOficina' ? 'Oficina' : 'SharePoint');

export const NOMBRE_CANAL: Record<CanalRecepcion, string> = {
  WhatsApp: 'WhatsApp',
  Correspondencia: 'Correspondencia',
  Correo: 'Correo',
  Otro: 'Otro',
};
export const CANALES = Object.keys(NOMBRE_CANAL) as CanalRecepcion[];
export const TIPOS = Object.keys(NOMBRE_TIPO) as TipoSoporte[];

/** "Cargado por la oficina · WhatsApp". */
export const etiquetaCarga = (canal: CanalRecepcion | null | undefined) =>
  canal ? `Cargado por la oficina · ${NOMBRE_CANAL[canal]}` : 'Cargado por la oficina';

/** Lo que escribe la oficina de un soporte. */
export interface DatosCarga {
  tipo: TipoSoporte;
  categoria?: string | null;
  valorDeclarado: number;
  fechaAproximada?: string | null;
  canal: CanalRecepcion;
  nota?: string | null;
  nombreVendedor?: string | null;
  documentoVendedor?: string | null;
  celularVendedor?: string | null;
}

/** Tipos que acepta el servidor (los revisa por el contenido, no por la extensión). */
export const TIPOS_ARCHIVO = ['image/jpeg', 'image/png', 'image/webp', 'application/pdf'];
export const MAXIMO_ARCHIVOS = 4;
/** Cada archivo: tope del almacén. */
export const TAMANO_MAXIMO_ARCHIVO = 15 * 1024 * 1024;
/** Todo el envío de un soporte (Caddy corta en 20 MB). */
export const TAMANO_MAXIMO_ENVIO = 19 * 1024 * 1024;

/**
 * Carga un soporte con sus archivos (frente y respaldo, o un PDF). Usa XMLHttpRequest porque fetch no informa el
 * avance de la subida. La misma clave de idempotencia en un reintento no crea dos soportes.
 */
export async function cargarSoporte(
  viajeId: number,
  datos: DatosCarga,
  archivos: File[],
  clave: string,
  alAvanzar?: (fraccion: number) => void,
): Promise<Soporte> {
  let token = leerTokenCsrf();
  if (!token) {
    await renovarTokenCsrf();
    token = leerTokenCsrf();
  }
  const form = new FormData();
  for (const [campo, valor] of Object.entries(datos)) {
    if (valor !== null && valor !== undefined && valor !== '') form.append(campo, String(valor));
  }
  for (const archivo of archivos) form.append('archivos', archivo, archivo.name);

  return new Promise<Soporte>((resolver, rechazar) => {
    const xhr = new XMLHttpRequest();
    xhr.open('POST', `${API_BASE_URL}/api/viajes/${viajeId}/soportes`);
    xhr.withCredentials = true;
    xhr.responseType = 'text';
    xhr.setRequestHeader('Accept', 'application/json, application/problem+json');
    xhr.setRequestHeader(ENCABEZADO_IDEMPOTENCIA, clave);
    if (token) xhr.setRequestHeader(CSRF_HEADER, token);
    xhr.upload.onprogress = (e) => {
      if (e.lengthComputable && alAvanzar) alAvanzar(e.loaded / e.total);
    };
    xhr.onerror = () =>
      rechazar(new ApiError({ status: 0, title: 'Sin conexión', detail: 'Se cortó la conexión mientras se subía. Intente de nuevo.' }));
    xhr.onload = () => {
      let cuerpo: Record<string, unknown> | null = null;
      try {
        cuerpo = xhr.responseText ? (JSON.parse(xhr.responseText) as Record<string, unknown>) : null;
      } catch {
        cuerpo = null;
      }
      if (xhr.status >= 200 && xhr.status < 300 && cuerpo) {
        resolver(cuerpo as unknown as Soporte);
        return;
      }
      const reintentar = xhr.getResponseHeader('Retry-After');
      rechazar(
        new ApiError({
          status: xhr.status,
          title: (cuerpo?.title as string) ?? 'No se pudo cargar',
          detail:
            (cuerpo?.detail as string) ??
            (xhr.status === 413 ? 'Los archivos pesan demasiado: hasta 15 MB cada uno y 19 MB entre todos.' : 'No se pudo cargar el soporte.'),
          fieldErrors: cuerpo?.errors as Record<string, string[]> | undefined,
          retryAfterSeconds: reintentar ? parseInt(reintentar, 10) || undefined : undefined,
        }),
      );
    };
    xhr.send(form);
  });
}

export const editarCarga = (id: number, datos: DatosCarga & { version: number }) =>
  apiClient<Soporte>(`/api/soportes/${id}/carga`, { method: 'PUT', body: { ...datos } });

export const borrarSoporte = (id: number, datos: { motivo?: string | null; version: number }) =>
  apiClient<void>(`/api/soportes/${id}/borrar`, { method: 'POST', body: datos });

