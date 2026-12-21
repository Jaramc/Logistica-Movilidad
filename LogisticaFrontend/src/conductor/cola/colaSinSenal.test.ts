import 'fake-indexeddb/auto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { encolar, enviarPendientes, listarPendientes, vaciarCola } from './colaSinSenal';
import { textoPendientes } from './textoPendientes';

/** Servidor falso: anota cada envío (con su Idempotency-Key) y responde lo que diga la prueba. */
function servidor(responder: () => Response | Promise<Response>) {
  const envios: { url: string; clave: string | null }[] = [];
  const fetchFalso = vi.fn(async (url: string, init?: RequestInit) => {
    if (url.endsWith('/auth/antiforgery')) {
      document.cookie = 'XSRF-TOKEN-CONDUCTOR=token-de-prueba; path=/';
      return new Response(null, { status: 204 });
    }
    envios.push({ url, clave: new Headers(init?.headers).get('Idempotency-Key') });
    return responder();
  });
  vi.stubGlobal('fetch', fetchFalso);
  return envios;
}

const sinSenal = () => Promise.reject(new TypeError('Failed to fetch'));
const creado = () => new Response(JSON.stringify({ id: 1 }), { status: 201, headers: { 'Content-Type': 'application/json' } });

const gasto = (valor: number) => ({
  tipo: 'gasto' as const,
  viajeId: 7,
  campos: { tipo: 'TiquetePeaje', categoria: 'Peajes', valor: String(valor) },
  fotos: [new Blob([new Uint8Array([0xff, 0xd8, 0xff, 0xe0])], { type: 'image/jpeg' })],
  resumen: `Peajes · ${valor}`,
});

describe('cola sin señal', () => {
  beforeEach(async () => {
    await vaciarCola();
  });
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('guarda el gasto con su foto y su clave desde que se crea', async () => {
    const pendiente = await encolar(gasto(18_700));
    const [guardado] = await listarPendientes();
    expect(guardado?.id).toBe(pendiente.id);
    expect(guardado?.claveIdempotencia).toMatch(/^[0-9a-f-]{36}$/);
    expect(guardado?.tipo === 'gasto' && guardado.fotos).toHaveLength(1);
    expect(textoPendientes(await listarPendientes())).toBe('1 gasto pendiente por enviar');
  });

  it('sin señal se queda en la cola; al volver se envía una sola vez, con la misma clave', async () => {
    let conSenal = false;
    const envios = servidor(() => (conSenal ? creado() : sinSenal()));
    const pendiente = await encolar(gasto(18_700));

    expect(await enviarPendientes()).toBe(0);
    expect(await enviarPendientes()).toBe(0);
    const [esperando] = await listarPendientes();
    expect(esperando?.intentos).toBe(2);
    expect(esperando?.rechazo).toBeNull();

    conSenal = true;
    expect(await enviarPendientes()).toBe(1);
    expect(await listarPendientes()).toEqual([]);
    expect(await enviarPendientes()).toBe(0);

    expect(envios.map((e) => e.clave)).toEqual([pendiente.claveIdempotencia, pendiente.claveIdempotencia, pendiente.claveIdempotencia]);
    expect(envios.every((e) => e.url === '/api/conductor/viajes/7/soportes')).toBe(true);
  });

  it('dos reintentos a la vez no mandan dos veces el mismo gasto', async () => {
    let soltar!: () => void;
    const envios = servidor(() => new Promise<Response>((r) => { soltar = () => r(creado()); }));
    await encolar(gasto(50_000));
    const primero = enviarPendientes();
    const segundo = enviarPendientes();
    await vi.waitFor(() => expect(envios).toHaveLength(1));
    soltar();
    expect(await primero).toBe(1);
    expect(await segundo).toBe(1);
    expect(envios).toHaveLength(1);
  });

  it('si la oficina lo rechaza, guarda el motivo y no lo reintenta solo', async () => {
    const envios = servidor(() => new Response(JSON.stringify({ title: 'x', detail: 'Este viaje ya fue aprobado y no recibe más gastos.' }), {
      status: 409, headers: { 'Content-Type': 'application/problem+json' },
    }));
    await encolar(gasto(10_000));
    expect(await enviarPendientes()).toBe(0);
    const [rechazado] = await listarPendientes();
    expect(rechazado?.rechazo).toBe('Este viaje ya fue aprobado y no recibe más gastos.');
    await enviarPendientes();
    expect(envios).toHaveLength(1);
    expect(textoPendientes(await listarPendientes())).toBeNull();
  });

  it('se detiene en la primera falla de red y respeta el orden', async () => {
    const envios = servidor(sinSenal);
    await encolar(gasto(1_000));
    await encolar({ tipo: 'reporte', cuerpo: { tipo: 'Otro', nota: 'Llanta pinchada' }, resumen: 'Otra novedad' });
    await enviarPendientes();
    expect(envios).toHaveLength(1);
    expect(textoPendientes(await listarPendientes())).toBe('1 gasto pendiente y 1 novedad pendiente por enviar');
  });
});
