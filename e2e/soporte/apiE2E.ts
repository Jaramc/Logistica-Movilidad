import { request, type APIRequestContext, type APIResponse } from '@playwright/test';
import { leerEntorno } from './entorno';

export type Rol = 'Administrador' | 'Revisor' | 'Consulta';

export interface UsuarioSembrado {
  id: string;
  rol: Rol;
  email: string;
  nombre: string;
  password: string;
  claveTotp: string;
  codigosRecuperacion: string[];
}

export interface ConductorSembrado {
  id: number;
  codigo: string;
  nombre: string;
  cedula: string;
  entraObjectId: string;
  cuentaMicrosoft: string;
}

export interface VehiculoSembrado {
  id: number;
  placa: string;
  tipo: string;
}

export interface Semilla {
  usuarios: UsuarioSembrado[];
  conductores: ConductorSembrado[];
  vehiculos: VehiculoSembrado[];
  ahora: string;
}

export type Lista = 'Perfiles' | 'Viajes' | 'Soportes' | 'Reportes' | 'Placas';

/** Campos de SharePoint con su nombre exacto (distinguen mayúsculas: PlacaLookupId, Listo…). */
export type Campos = Record<string, string | number | boolean | null>;

export interface ElementoSitio {
  id: number;
  autor: string;
  campos: Record<string, unknown>;
  adjuntos: string[];
}

export type ArchivoE2E = 'planilla_01.jpg' | 'factura_qr_01.jpg' | 'peaje_01.jpg' | 'recibo_01.jpg'
  | 'caseta_01.jpg' | 'caseta_02.jpg' | 'desconocido_01.jpg';

/**
 * Cliente del controlador de soporte /api/_e2e (bloque 1). Pasa por el mismo proxy que el navegador
 * y manda el secreto en X-E2E-Secreto. Cualquier respuesta que no sea 2xx es un error de la prueba.
 */
export class ApiE2E {
  private constructor(private readonly http: APIRequestContext) {}

  static async crear(): Promise<ApiE2E> {
    const entorno = leerEntorno();
    const http = await request.newContext({
      baseURL: `${entorno.urlFrontend}/api/_e2e/`,
      ignoreHTTPSErrors: true,
      extraHTTPHeaders: { 'X-E2E-Secreto': entorno.secreto },
    });
    return new ApiE2E(http);
  }

  async cerrar(): Promise<void> {
    await this.http.dispose();
  }

  private async json<T>(respuesta: Promise<APIResponse>): Promise<T> {
    const r = await respuesta;
    if (!r.ok()) {
      throw new Error(`/api/_e2e respondió ${r.status()} en ${r.url()}: ${(await r.text()).slice(0, 500)}`);
    }
    const texto = await r.text();
    return (texto ? JSON.parse(texto) : undefined) as T;
  }

  reiniciar(semilla: 'minima' | 'vacia' = 'minima'): Promise<Semilla> {
    return this.json(this.http.post('reiniciar', { data: { semilla } }));
  }

  sincronizar(): Promise<{ ejecutado: boolean; soportesLeidos: number }> {
    return this.json(this.http.post('sincronizar'));
  }

  tareaDiaria(): Promise<{ viajesReevaluados: number }> {
    return this.json(this.http.post('tarea-diaria'));
  }

  expedientesPendientes(): Promise<{ generados: number }> {
    return this.json(this.http.post('expedientes-pendientes'));
  }

  reloj(): Promise<{ ahora: string; desfase: string }> {
    return this.json(this.http.get('reloj'));
  }

  /** Adelanta el reloj de toda la app (formato TimeSpan de .NET, p. ej. "31.00:00:00"). Vence las sesiones. */
  avanzarReloj(avanzar: string): Promise<{ ahora: string; desfase: string }> {
    return this.json(this.http.post('reloj', { data: { avanzar } }));
  }

  async archivo(nombre: ArchivoE2E): Promise<Buffer> {
    const r = await this.http.get(`archivos/${nombre}`);
    if (!r.ok()) throw new Error(`No existe el archivo de prueba ${nombre}.`);
    return r.body();
  }

  /** Documento OpenAPI 3.0 de la API (Swashbuckle). */
  openapi(): Promise<{ paths: Record<string, Record<string, unknown>> }> {
    return this.json(this.http.get('openapi'));
  }

  placas(): Promise<Record<string, number>> {
    return this.json(this.http.get('sitio/placas'));
  }

  async crear(lista: Lista, autor: string, campos: Campos): Promise<number> {
    const r = await this.json<{ id: number }>(this.http.post(`sitio/${lista}`, { data: { autor, campos } }));
    return r.id;
  }

  editar(lista: Lista, id: number, autor: string, campos: Campos): Promise<ElementoSitio> {
    return this.json(this.http.patch(`sitio/${lista}/${id}`, { data: { autor, campos } }));
  }

  adjuntar(lista: Lista, id: number, adjunto: { nombre: string; archivo?: ArchivoE2E; base64?: string; autor?: string }): Promise<ElementoSitio> {
    return this.json(this.http.post(`sitio/${lista}/${id}/adjuntos`, { data: adjunto }));
  }

  elemento(lista: Lista, id: number): Promise<ElementoSitio> {
    return this.json(this.http.get(`sitio/${lista}/${id}`));
  }

  escrituras(): Promise<{ lista: string; id: number; campos: Record<string, unknown> }[]> {
    return this.json(this.http.get('sitio/escrituras'));
  }
}
