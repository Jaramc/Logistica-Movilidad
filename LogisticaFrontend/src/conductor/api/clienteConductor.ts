import { ApiError, type ProblemDetails } from '../../api/types';

/**
 * Cliente HTTP de la app del conductor. Va aparte del panel: su propia cookie de sesión (la pone el backend) y su
 * propio token antiforgery (XSRF-TOKEN-CONDUCTOR), así abrir la app y el panel en el mismo navegador no se pisan.
 * Siempre mismo origen y rutas /api/conductor: nunca manda credenciales a otro sitio.
 */
export const COOKIE_CSRF_CONDUCTOR = 'XSRF-TOKEN-CONDUCTOR';
export const ENCABEZADO_CSRF = 'X-XSRF-TOKEN';
const PREFIJO = '/api/conductor/';
const TIEMPO_MAXIMO_MS = 60_000;

/** Un 401 aquí significa que la sesión ya no sirve (salvo en el ingreso, donde es "clave incorrecta"). */
type Oyente = () => void;
const oyentesSesion = new Set<Oyente>();
export function alPerderSesion(oyente: Oyente): () => void {
  oyentesSesion.add(oyente);
  return () => oyentesSesion.delete(oyente);
}

export function leerTokenCsrf(): string | null {
  const par = document.cookie.split(';').map((c) => c.trim()).find((c) => c.startsWith(`${COOKIE_CSRF_CONDUCTOR}=`));
  return par ? decodeURIComponent(par.slice(COOKIE_CSRF_CONDUCTOR.length + 1)) : null;
}

/**
 * Pide un token antiforgery nuevo. El token va ligado a quien lo pidió: antes de ingresar se renueva siempre, porque
 * el que quedó guardado puede ser de una sesión que ya venció o que la oficina cerró.
 */
export async function renovarTokenCsrf(): Promise<void> {
  try {
    await fetch(`${PREFIJO}auth/antiforgery`, { credentials: 'include' });
  } catch {
    // Sin señal: la petición que sigue dirá lo mismo.
  }
}

/** Sin señal o el servidor no contestó: el envío se puede repetir más tarde con la misma clave. */
export function esFallaDeRed(error: unknown): boolean {
  return error instanceof ApiError && (error.status === 0 || error.status === 408 || error.status === 499 || error.status >= 502);
}

/** Mensaje para el conductor: claro y sin códigos técnicos. */
export function mensajeDeError(error: unknown, porDefecto = 'No se pudo completar. Intenta de nuevo.'): string {
  if (!(error instanceof ApiError)) return porDefecto;
  if (error.status === 0) return 'No hay señal. Revisa tu conexión e intenta de nuevo.';
  if (error.status === 429) {
    return error.retryAfterSeconds
      ? `Hiciste muchos intentos seguidos. Espera ${error.retryAfterSeconds} segundos e intenta de nuevo.`
      : error.detail || 'Hiciste muchos intentos seguidos. Espera un momento e intenta de nuevo.';
  }
  if (error.status >= 500) return 'El sistema no respondió. Intenta de nuevo en un momento.';
  const campos = [...new Set(Object.values(error.fieldErrors ?? {}).flat())];
  if (campos.length) return campos.join(' ');
  return error.detail || porDefecto;
}

export interface OpcionesPeticion {
  method?: 'GET' | 'POST';
  body?: Record<string, unknown> | FormData;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

async function problema(respuesta: Response): Promise<ApiError> {
  let cuerpo: ProblemDetails = {};
  try {
    cuerpo = (await respuesta.json()) as ProblemDetails;
  } catch {
    // Una respuesta sin JSON (por ejemplo, un 502 del proxy): se queda con el mensaje por defecto.
  }
  const retry = Number.parseInt(respuesta.headers.get('Retry-After') ?? '', 10);
  const error = new ApiError({
    status: respuesta.status,
    title: cuerpo.title ?? '',
    detail: typeof cuerpo.detail === 'string' ? cuerpo.detail : '',
    fieldErrors: cuerpo.errors,
    retryAfterSeconds: Number.isFinite(retry) && retry > 0 ? retry : undefined,
  });
  return Object.assign(error, { codigo: typeof cuerpo.codigo === 'string' ? cuerpo.codigo : undefined });
}

/** Código propio del problema (por ejemplo, "consentimiento_pendiente"). */
export const codigoDe = (error: unknown): string | undefined => (error as { codigo?: string } | null)?.codigo;

export async function pedir(ruta: string, opciones: OpcionesPeticion = {}): Promise<Response> {
  if (!ruta.startsWith(PREFIJO)) throw new Error(`Ruta no permitida: ${ruta}`);
  const metodo = opciones.method ?? 'GET';
  const headers = new Headers(opciones.headers);
  headers.set('Accept', 'application/json, application/problem+json');
  let cuerpo: BodyInit | undefined;
  if (opciones.body instanceof FormData) cuerpo = opciones.body;
  else if (opciones.body) {
    headers.set('Content-Type', 'application/json');
    cuerpo = JSON.stringify(opciones.body);
  }

  const tiempo = new AbortController();
  const reloj = setTimeout(() => tiempo.abort(), TIEMPO_MAXIMO_MS);
  const senal = opciones.signal ? AbortSignal.any([opciones.signal, tiempo.signal]) : tiempo.signal;
  try {
    if (metodo !== 'GET') {
      if (!leerTokenCsrf()) await renovarTokenCsrf();
      const token = leerTokenCsrf();
      if (token) headers.set(ENCABEZADO_CSRF, token);
    }
    const respuesta = await fetch(ruta, { method: metodo, headers, body: cuerpo, credentials: 'include', signal: senal });
    if (!respuesta.ok) {
      const error = await problema(respuesta);
      if (respuesta.status === 401 && !ruta.startsWith(`${PREFIJO}auth/ingresar`)) oyentesSesion.forEach((o) => o());
      throw error;
    }
    return respuesta;
  } catch (error) {
    if (error instanceof ApiError) throw error;
    throw new ApiError({ status: 0, title: '', detail: '' });
  } finally {
    clearTimeout(reloj);
  }
}

export async function pedirJson<T>(ruta: string, opciones: OpcionesPeticion = {}): Promise<T> {
  const respuesta = await pedir(ruta, opciones);
  if (respuesta.status === 204) return undefined as T;
  return (await respuesta.json()) as T;
}
