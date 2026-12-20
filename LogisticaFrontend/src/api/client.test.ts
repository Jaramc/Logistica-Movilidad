import { describe, it, expect, afterEach, vi } from 'vitest';
import { apiClient } from './client';
import { ApiError } from './types';

describe('client.ts - Cliente HTTP Unificado y Manejo RFC 7807', () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
    vi.restoreAllMocks();
  });

  it('procesa respuestas exitosas en JSON', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: true,
      status: 200,
      headers: new Headers({ 'content-type': 'application/json' }),
      json: async () => ({ resultado: 'ok' }),
    });

    const res = await apiClient<{ resultado: string }>('/api/test');
    expect(res.resultado).toBe('ok');
  });

  it('captura error 413 (Payload Too Large) y devuelve mensaje de usuario claro', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 413,
      statusText: 'Payload Too Large',
      headers: new Headers({ 'content-type': 'application/problem+json' }),
      json: async () => ({
        status: 413,
        title: 'Payload Too Large',
        detail: 'Request entity too large',
      }),
    });

    await expect(apiClient('/api/upload')).rejects.toThrowError(ApiError);

    try {
      await apiClient('/api/upload');
    } catch (err: any) {
      expect(err).toBeInstanceOf(ApiError);
      expect(err.status).toBe(413);
      expect(err.getMensajeUsuario()).toContain('10 MB');
    }
  });

  it('captura error 415 (Unsupported Media Type)', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 415,
      statusText: 'Unsupported Media Type',
      headers: new Headers({ 'content-type': 'application/problem+json' }),
      json: async () => ({
        status: 415,
        title: 'Unsupported Media Type',
      }),
    });

    try {
      await apiClient('/api/upload');
    } catch (err: any) {
      expect(err.status).toBe(415);
      expect(err.getMensajeUsuario()).toContain('PDF, JPG o PNG legítimo');
    }
  });

  it('captura error 429 (Rate Limit) respetando cabecera Retry-After', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 429,
      statusText: 'Too Many Requests',
      headers: new Headers({
        'content-type': 'application/problem+json',
        'Retry-After': '45',
      }),
      json: async () => ({
        status: 429,
        title: 'Too Many Requests',
      }),
    });

    try {
      await apiClient('/api/ocr');
    } catch (err: any) {
      expect(err.status).toBe(429);
      expect(err.retryAfterSeconds).toBe(45);
      expect(err.getMensajeUsuario()).toContain('Espere 45 segundos');
    }
  });

  it('un 429 sin Retry-After (un cupo, como el diario de Movi) muestra la explicación del servidor', async () => {
    expect.assertions(2);
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 429,
      statusText: 'Too Many Requests',
      headers: new Headers({ 'content-type': 'application/problem+json' }),
      json: async () => ({
        status: 429,
        title: 'Movi llegó a su límite de hoy',
        detail: 'Ya hizo todas las preguntas a Movi que se permiten por día.',
      }),
    });

    try {
      await apiClient('/api/movi/mensajes', { method: 'POST', body: {} });
    } catch (err: any) {
      expect(err.status).toBe(429);
      expect(err.getMensajeUsuario()).toBe('Ya hizo todas las preguntas a Movi que se permiten por día.');
    }
  });

  it('captura error 503 (Base de datos desconectada) sin romper el cliente', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 503,
      statusText: 'Service Unavailable',
      headers: new Headers({ 'content-type': 'application/problem+json' }),
      json: async () => ({
        status: 503,
        title: 'Servicio no disponible',
        detail: 'La base de datos PostgreSQL no está conectada todavía.',
      }),
    });

    try {
      await apiClient('/api/guardar');
    } catch (err: any) {
      expect(err.status).toBe(503);
      expect(err.getMensajeUsuario()).toContain('PostgreSQL');
    }
  });

  it('captura error 500 y adjunta el correlationId sin filtrar stack traces técnicos', async () => {
    globalThis.fetch = vi.fn().mockResolvedValue({
      ok: false,
      status: 500,
      statusText: 'Internal Server Error',
      headers: new Headers({ 'content-type': 'application/problem+json' }),
      json: async () => ({
        status: 500,
        title: 'Internal Server Error',
        detail: 'System.NullReferenceException at Service.cs:line 182...',
        correlationId: 'REQ-AZURE-998811',
      }),
    });

    try {
      await apiClient('/api/ocr');
    } catch (err: any) {
      expect(err.status).toBe(500);
      expect(err.correlationId).toBe('REQ-AZURE-998811');
      const msg = err.getMensajeUsuario();
      expect(msg).not.toContain('NullReferenceException');
      expect(msg).toContain('REQ-AZURE-998811');
    }
  });

  it('maneja cancelación explícita mediante AbortController', async () => {
    const controller = new AbortController();
    controller.abort('Cancelado por el usuario');

    globalThis.fetch = vi.fn().mockRejectedValue(new DOMException('The user aborted a request.', 'AbortError'));

    await expect(apiClient('/api/test', { signal: controller.signal })).rejects.toThrow(ApiError);
  });
});

describe('client.ts - Protección CSRF y credenciales', () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
    vi.restoreAllMocks();
  });

  const okJson = () => ({
    ok: true,
    status: 200,
    headers: new Headers({ 'content-type': 'application/json' }),
    json: async () => ({}),
  });

  it('envía X-XSRF-TOKEN y credentials: include en un POST', async () => {
    document.cookie = 'XSRF-TOKEN=token-de-prueba; path=/';
    const fetchMock = vi.fn().mockResolvedValue(okJson());
    globalThis.fetch = fetchMock;

    await apiClient('/api/planillas', { method: 'POST', body: { a: 1 } });

    const [url, init] = fetchMock.mock.calls[0]!;
    expect(url).toBe('/api/planillas');
    expect(init.credentials).toBe('include');
    expect((init.headers as Headers).get('X-XSRF-TOKEN')).toBe('token-de-prueba');
  });

  it('pide el token antiforgery si aún no existe la cookie', async () => {
    const fetchMock = vi.fn().mockImplementation(async (url: string) => {
      if (url === '/api/auth/antiforgery') {
        document.cookie = 'XSRF-TOKEN=nuevo; path=/';
        return { ok: true, status: 204, headers: new Headers() };
      }
      return okJson();
    });
    globalThis.fetch = fetchMock;

    await apiClient('/api/auth/login', { method: 'POST', body: { email: 'a', password: 'b' } });

    expect(fetchMock.mock.calls[0]![0]).toBe('/api/auth/antiforgery');
    expect((fetchMock.mock.calls[1]![1].headers as Headers).get('X-XSRF-TOKEN')).toBe('nuevo');
  });

  it('no envía el token en un GET', async () => {
    document.cookie = 'XSRF-TOKEN=token-de-prueba; path=/';
    const fetchMock = vi.fn().mockResolvedValue(okJson());
    globalThis.fetch = fetchMock;

    await apiClient('/api/planillas');

    expect((fetchMock.mock.calls[0]![1].headers as Headers).has('X-XSRF-TOKEN')).toBe(false);
  });

  it('rechaza rutas absolutas para no enviar cookies a otros orígenes', async () => {
    await expect(apiClient('https://otro-sitio.example/api')).rejects.toThrow();
  });
});
