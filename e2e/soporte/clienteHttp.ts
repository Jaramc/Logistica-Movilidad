import { request, type APIRequestContext, type APIResponse } from '@playwright/test';
import { URL_FRONTEND } from './entorno';
import type { Guardias } from './guardias';

/**
 * Cliente HTTP sin navegador, con su propio frasco de cookies y el token CSRF, que pasa por el mismo
 * proxy que el navegador. Para los ataques a la API: cada instancia es otra "persona". Los 5xx se
 * registran en los guardias.
 */
export class ClienteHttp {
  private constructor(
    readonly http: APIRequestContext,
    private readonly guardias: Guardias,
  ) {}

  static async crear(guardias: Guardias, cookies?: { name: string; value: string }[]): Promise<ClienteHttp> {
    const http = await request.newContext({
      baseURL: URL_FRONTEND,
      ignoreHTTPSErrors: true,
      storageState: cookies
        ? {
            cookies: cookies.map((c) => ({
              name: c.name, value: c.value, domain: 'localhost', path: '/', expires: -1, httpOnly: true, secure: true, sameSite: 'Strict' as const,
            })),
            origins: [],
          }
        : { cookies: [], origins: [] }, // sin esto heredaría la sesión de test.use({ rol })
    });
    return new ClienteHttp(http, guardias);
  }

  async cookies(): Promise<{ name: string; value: string; httpOnly: boolean; secure: boolean; sameSite: string; path: string; domain: string }[]> {
    return (await this.http.storageState()).cookies;
  }

  async cookie(nombre: string): Promise<string | undefined> {
    return (await this.cookies()).find((c) => c.name === nombre)?.value;
  }

  private async csrf(): Promise<string> {
    let token = await this.cookie('XSRF-TOKEN');
    if (!token) {
      await this.http.get('/api/auth/antiforgery');
      token = await this.cookie('XSRF-TOKEN');
    }
    return token!;
  }

  private registrar(metodo: string, r: APIResponse): APIResponse {
    this.guardias.registrarRespuesta(metodo, r.url(), r.status());
    return r;
  }

  async get(ruta: string, headers?: Record<string, string>): Promise<APIResponse> {
    return this.registrar('GET', await this.http.get(ruta, { headers }));
  }

  async enviar(metodo: string, ruta: string, cuerpo?: unknown, headers?: Record<string, string>): Promise<APIResponse> {
    const r = await this.http.fetch(ruta, {
      method: metodo,
      data: cuerpo ?? {},
      // Como el frontend (H39): una clave de idempotencia nueva por envío, salvo que la prueba fije otra.
      headers: { 'X-XSRF-TOKEN': await this.csrf(), 'Idempotency-Key': crypto.randomUUID(), ...headers },
    });
    return this.registrar(metodo, r);
  }

  login(email: string, password: string, headers?: Record<string, string>): Promise<APIResponse> {
    return this.enviar('POST', '/api/auth/login', { email, password }, headers);
  }

  login2fa(codigo: string): Promise<APIResponse> {
    return this.enviar('POST', '/api/auth/login-2fa', { codigo });
  }

  loginRecuperacion(codigo: string): Promise<APIResponse> {
    return this.enviar('POST', '/api/auth/login-recuperacion', { codigo });
  }

  logout(): Promise<APIResponse> {
    return this.enviar('POST', '/api/auth/logout');
  }

  async cerrar(): Promise<void> {
    await this.http.dispose();
  }
}

/** Cuerpo de un ProblemDetails sin el traceId, para comparar respuestas entre sí. */
export async function problemaSinTraza(r: APIResponse): Promise<string> {
  const texto = await r.text();
  try {
    const { traceId: _t, ...resto } = JSON.parse(texto) as Record<string, unknown>;
    return JSON.stringify(resto);
  } catch {
    return texto;
  }
}
