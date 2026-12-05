import { apiClient } from '../../api/client';

export type EstadoSoporte = 'Recibido' | 'Leido' | 'Aceptado' | 'Rechazado';
export type TipoSoporte = 'FacturaElectronica' | 'TiquetePeaje' | 'ReciboPOS' | 'ReciboInformal';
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
}

export interface SoportesViaje {
  soportes: Soporte[];
  totalAceptado: number;
  totalPlanilla: number | null;
  fotosPlanilla: ArchivoSoporte[];
}

export const listarSoportesViaje = (viajeId: number) => apiClient<SoportesViaje>(`/api/viajes/${viajeId}/soportes`);

export const aceptarSoporte = (id: number, datos: { valorAceptado?: number | null; justificacion?: string | null; version: number }) =>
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
};
