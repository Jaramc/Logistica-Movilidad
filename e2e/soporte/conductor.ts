import type { ApiE2E, ArchivoE2E, Campos, ConductorSembrado, ElementoSitio } from './apiE2E';

export type TipoSoporte = 'FacturaElectronica' | 'TiquetePeaje' | 'ReciboInformal' | 'ReciboPOS';

export interface DatosViaje {
  placa: string;
  origen?: string;
  destino?: string;
  cliente?: string;
  manifiesto?: string | null;
  flete?: number;
  anticipoDeclarado?: number;
  /** ISO 8601. Por defecto, el 1 de noviembre de 2026 a medianoche de Colombia. */
  fechaInicio?: string;
  /** Campos adicionales o que reemplazan a los anteriores (ataques). */
  extra?: Campos;
}

export interface DatosSoporte {
  viaje: number;
  tipo: TipoSoporte | string;
  valor: number;
  categoria: string;
  archivo?: ArchivoE2E;
  nombreArchivo?: string;
  base64?: string;
  nota?: string;
  nombreVendedor?: string;
  documentoVendedor?: string;
  /** false: la app aún no hizo el segundo guardado (la ingesta lo ignora). */
  listo?: boolean;
  extra?: Campos;
}

/**
 * Lo que hace un conductor desde la app de SharePoint, por el controlador de soporte. Cada método
 * escribe en el falso como este conductor (createdBy). La sincronización no corre sola: llame a
 * ApiE2E.sincronizar() cuando la prueba lo necesite.
 */
export class Conductor {
  constructor(
    private readonly api: ApiE2E,
    readonly datos: ConductorSembrado,
  ) {}

  get oid(): string {
    return this.datos.entraObjectId;
  }

  crearPerfil(): Promise<number> {
    return this.api.crear('Perfiles', this.oid, {});
  }

  async abrirViaje(v: DatosViaje): Promise<number> {
    const placas = await this.api.placas();
    const placaId = placas[v.placa];
    if (placaId === undefined) throw new Error(`La placa ${v.placa} no está publicada en el sitio.`);
    return this.api.crear('Viajes', this.oid, {
      PlacaLookupId: placaId,
      Origen: v.origen ?? 'BUENAVENTURA',
      Destino: v.destino ?? 'MEDELLIN',
      Cliente: v.cliente ?? 'CLIENTE E2E',
      Manifiesto: v.manifiesto === undefined ? 'MAN-E2E-01' : v.manifiesto,
      Flete: v.flete ?? 3_000_000,
      AnticipoDeclarado: v.anticipoDeclarado ?? 0,
      FechaInicio: v.fechaInicio ?? '2026-11-01T05:00:00Z',
      EstadoApp: 'Abierto',
      ...v.extra,
    });
  }

  /** Crea el soporte (Listo = No), sube la foto y, si listo (por defecto), lo marca en un segundo guardado. */
  async subirSoporte(s: DatosSoporte): Promise<number> {
    const id = await this.api.crear('Soportes', this.oid, {
      ViajeLookupId: s.viaje,
      Tipo: s.tipo,
      ValorConductor: s.valor,
      Categoria: s.categoria,
      Nota: s.nota ?? null,
      NombreVendedor: s.nombreVendedor ?? null,
      DocumentoVendedor: s.documentoVendedor ?? null,
      CapturadoEn: '2026-11-02T13:45:10Z',
      ...s.extra,
    });
    if (s.archivo || s.base64) {
      await this.api.adjuntar('Soportes', id, {
        nombre: s.nombreArchivo ?? s.archivo ?? 'foto.jpg',
        archivo: s.archivo,
        base64: s.base64,
      });
    }
    if (s.listo !== false) await this.marcarListo(id);
    return id;
  }

  marcarListo(soporte: number): Promise<ElementoSitio> {
    return this.api.editar('Soportes', soporte, this.oid, { Listo: true });
  }

  /** Adjunta la foto de la planilla y cambia EstadoApp a EnviadoARevision. */
  async enviarARevision(viaje: number, planilla: ArchivoE2E = 'planilla_01.jpg'): Promise<ElementoSitio> {
    await this.api.adjuntar('Viajes', viaje, { nombre: planilla, archivo: planilla, autor: this.oid });
    return this.api.editar('Viajes', viaje, this.oid, { EstadoApp: 'EnviadoARevision' });
  }

  crearReporte(campos: Campos): Promise<number> {
    return this.api.crear('Reportes', this.oid, campos);
  }

  /** Edita como este conductor cualquier elemento, aunque no lo haya creado (ataques). */
  editar(lista: Parameters<ApiE2E['editar']>[0], id: number, campos: Campos): Promise<ElementoSitio> {
    return this.api.editar(lista, id, this.oid, campos);
  }
}
