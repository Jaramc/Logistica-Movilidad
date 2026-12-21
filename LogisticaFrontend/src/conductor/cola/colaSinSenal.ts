import { ApiError } from '../../api/types';
import { esFallaDeRed, mensajeDeError, pedir } from '../api/clienteConductor';

/**
 * Cola de envíos en IndexedDB para cuando no hay señal (los conductores están en carretera). Cada gasto o novedad se
 * guarda aquí, con sus fotos, ANTES de intentar mandarlo, y lleva su Idempotency-Key desde que se crea: un
 * reintento (por un corte, un doble toque o porque se cerró la app a medio enviar) nunca registra dos veces.
 *
 * - Falla de red: se queda en la cola y se reintenta solo (al volver la señal, al abrir la app y cada minuto).
 * - El servidor lo rechazó (4xx): se queda con el motivo, para que el conductor lo vea y lo descarte.
 * - Enviado: se borra del dispositivo.
 */

export type TipoPendiente = 'gasto' | 'reporte';

/** La foto tal cual (bytes y tipo): se guarda como ArrayBuffer, que todos los navegadores guardan bien en IndexedDB. */
export interface FotoGuardada {
  datos: ArrayBuffer;
  tipo: string;
}

interface GastoBase {
  tipo: 'gasto';
  viajeId: number;
  campos: Record<string, string>;
}

export interface PendienteGasto extends GastoBase {
  fotos: FotoGuardada[];
}

export interface PendienteReporte {
  tipo: 'reporte';
  cuerpo: Record<string, unknown>;
}

export type Pendiente = (PendienteGasto | PendienteReporte) & {
  id: string;
  claveIdempotencia: string;
  creadoEn: string;
  intentos: number;
  /** Motivo del rechazo del servidor. Con motivo ya no se reintenta solo. */
  rechazo: string | null;
  /** Una línea para el conductor: "Peajes · $18.700 · viaje 12". */
  resumen: string;
};

export type NuevoPendiente = ((GastoBase & { fotos: Blob[] }) | PendienteReporte) & { resumen: string };

const BASE = 'logistica-conductor';
const ALMACEN = 'pendientes';

function abrir(): Promise<IDBDatabase> {
  return new Promise((resolver, rechazar) => {
    const peticion = indexedDB.open(BASE, 1);
    peticion.onupgradeneeded = () => {
      if (!peticion.result.objectStoreNames.contains(ALMACEN)) peticion.result.createObjectStore(ALMACEN, { keyPath: 'id' });
    };
    peticion.onsuccess = () => resolver(peticion.result);
    peticion.onerror = () => rechazar(peticion.error);
  });
}

async function transaccion<T>(modo: IDBTransactionMode, accion: (almacen: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await abrir();
  try {
    return await new Promise<T>((resolver, rechazar) => {
      const tx = db.transaction(ALMACEN, modo);
      const peticion = accion(tx.objectStore(ALMACEN));
      tx.oncomplete = () => resolver(peticion.result);
      tx.onerror = () => rechazar(tx.error);
      tx.onabort = () => rechazar(tx.error);
    });
  } finally {
    db.close();
  }
}

type Oyente = () => void;
const oyentes = new Set<Oyente>();
/** Avisa cada vez que la cola cambia (para el contador "3 gastos pendientes"). */
export function alCambiarCola(oyente: Oyente): () => void {
  oyentes.add(oyente);
  return () => oyentes.delete(oyente);
}
const avisar = () => oyentes.forEach((o) => o());

export async function listarPendientes(): Promise<Pendiente[]> {
  const todos = await transaccion<Pendiente[]>('readonly', (a) => a.getAll() as IDBRequest<Pendiente[]>);
  return todos.sort((x, y) => x.creadoEn.localeCompare(y.creadoEn));
}

export async function encolar(nuevo: NuevoPendiente): Promise<Pendiente> {
  const contenido: PendienteGasto | PendienteReporte = nuevo.tipo === 'gasto'
    ? {
        tipo: 'gasto', viajeId: nuevo.viajeId, campos: nuevo.campos,
        fotos: await Promise.all(nuevo.fotos.map(async (f) => ({ datos: await leerBytes(f), tipo: f.type || 'image/jpeg' }))),
      }
    : { tipo: 'reporte', cuerpo: nuevo.cuerpo };
  const pendiente: Pendiente = {
    ...contenido,
    resumen: nuevo.resumen,
    id: crypto.randomUUID(),
    claveIdempotencia: crypto.randomUUID(),
    creadoEn: new Date().toISOString(),
    intentos: 0,
    rechazo: null,
  };
  await transaccion('readwrite', (a) => a.put(pendiente));
  avisar();
  return pendiente;
}

function leerBytes(foto: Blob): Promise<ArrayBuffer> {
  if (typeof foto.arrayBuffer === 'function') return foto.arrayBuffer();
  return new Promise((resolver, rechazar) => {
    const lector = new FileReader();
    lector.onload = () => resolver(lector.result as ArrayBuffer);
    lector.onerror = () => rechazar(lector.error);
    lector.readAsArrayBuffer(foto);
  });
}

async function guardar(pendiente: Pendiente): Promise<void> {
  await transaccion('readwrite', (a) => a.put(pendiente));
}

export async function descartar(id: string): Promise<void> {
  await transaccion('readwrite', (a) => a.delete(id));
  avisar();
}

export async function vaciarCola(): Promise<void> {
  await transaccion('readwrite', (a) => a.clear());
  avisar();
}

/** Arma la petición de un pendiente. Siempre con su misma clave. */
function peticionDe(pendiente: Pendiente): Promise<Response> {
  const headers = { 'Idempotency-Key': pendiente.claveIdempotencia };
  if (pendiente.tipo === 'gasto') {
    const form = new FormData();
    for (const [campo, valor] of Object.entries(pendiente.campos)) if (valor !== '') form.append(campo, valor);
    pendiente.fotos.forEach((foto, i) => form.append('fotos', new Blob([foto.datos], { type: foto.tipo }), nombreFoto(foto.tipo, i)));
    return pedir(`/api/conductor/viajes/${pendiente.viajeId}/soportes`, { method: 'POST', body: form, headers });
  }
  return pedir('/api/conductor/reportes', { method: 'POST', body: pendiente.cuerpo, headers });
}

function nombreFoto(tipo: string, i: number): string {
  const extension = tipo === 'image/png' ? 'png' : tipo === 'image/webp' ? 'webp' : 'jpg';
  return `foto-${i + 1}.${extension}`;
}

export type ResultadoEnvio = 'enviado' | 'sin-senal' | 'rechazado';

/**
 * Intenta mandar un pendiente. Lo borra si salió; si el servidor lo rechazó, guarda el motivo (y lo devuelve, junto
 * con el error, para mostrarlo en el formulario cuando el conductor está mirando).
 */
export async function enviarPendiente(pendiente: Pendiente): Promise<{ resultado: ResultadoEnvio; motivo?: string; error?: unknown }> {
  try {
    await peticionDe(pendiente);
    await descartar(pendiente.id);
    return { resultado: 'enviado' };
  } catch (error) {
    // La sesión venció (401) o la cuota se llenó (429): se intenta más tarde, sin marcarlo como rechazado.
    const reintentable = esFallaDeRed(error) || (error instanceof ApiError && (error.status === 401 || error.status === 429));
    const motivo = reintentable ? null : mensajeDeError(error, 'La oficina no pudo recibir este envío.');
    await guardar({ ...pendiente, intentos: pendiente.intentos + 1, rechazo: motivo });
    avisar();
    return reintentable ? { resultado: 'sin-senal' } : { resultado: 'rechazado', motivo: motivo!, error };
  }
}

let enCurso: Promise<number> | null = null;

/**
 * Manda los pendientes en orden, uno a la vez. Se detiene en la primera falla de red (no tiene sentido seguir
 * sin señal). Si ya hay una vuelta en curso, devuelve esa misma: nunca dos envíos del mismo pendiente a la vez.
 * Devuelve cuántos salieron.
 */
export function enviarPendientes(): Promise<number> {
  enCurso ??= (async () => {
    let enviados = 0;
    try {
      for (const pendiente of await listarPendientes()) {
        if (pendiente.rechazo) continue;
        const { resultado } = await enviarPendiente(pendiente);
        if (resultado === 'enviado') enviados++;
        if (resultado === 'sin-senal') break;
      }
    } finally {
      enCurso = null;
    }
    return enviados;
  })();
  return enCurso;
}
