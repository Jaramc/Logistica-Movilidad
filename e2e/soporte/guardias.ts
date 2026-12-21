import type { BrowserContext, Page } from '@playwright/test';

/**
 * Lo que hace fallar cualquier prueba (bloque 2):
 * - un dialog del navegador (alert, confirm, prompt): señal de XSS;
 * - errores en la consola del navegador o una excepción de la página sin manejar;
 * - una respuesta 5xx de la API.
 *
 * El navegador escribe en la consola "Failed to load resource: … status of 401" por cada respuesta
 * 4xx, aunque la app la maneje (p. ej. /api/auth/me sin sesión). Esas no son errores de la página:
 * se ignoran. Las 5xx se cuentan aparte, por la respuesta.
 */
export class Guardias {
  readonly problemas: string[] = [];
  private readonly esperados: { tipo: string; mensaje: RegExp; respuesta?: string; obligatorio: boolean }[] = [];
  /** Dialogs esperados que sí aparecieron, en orden. */
  readonly aceptados: string[] = [];
  /** Mensajes de consola que la prueba provoca a propósito (por ejemplo, cortar la red). */
  private readonly consolaEsperada: RegExp[] = [];

  /** Ignora los errores de consola que coincidan: solo para lo que la prueba provoca (sin señal). */
  ignorarConsola(mensaje: RegExp): void {
    this.consolaEsperada.push(mensaje);
  }

  /**
   * Un confirm o prompt que la app abre a propósito (desactivar, anular, reabrir…). El siguiente
   * dialog de ese tipo cuyo mensaje coincida se acepta (con la respuesta, si es un prompt) y no
   * cuenta como problema. Un esperado que nunca aparece sí es un problema, salvo con obligatorio = false.
   */
  esperarDialogo(tipo: 'confirm' | 'prompt', mensaje: RegExp, respuesta?: string, obligatorio = true): void {
    this.esperados.push({ tipo, mensaje, respuesta, obligatorio });
  }

  /** Problemas más los dialogs esperados que no aparecieron. */
  pendientes(): string[] {
    return [
      ...this.problemas,
      ...this.esperados.filter((e) => e.obligatorio).map((e) => `se esperaba un ${e.tipo} ${e.mensaje} que no apareció`),
    ];
  }

  vigilarContexto(contexto: BrowserContext, nombre = 'principal'): void {
    for (const pagina of contexto.pages()) this.vigilarPagina(pagina, nombre);
    contexto.on('page', (p) => this.vigilarPagina(p, nombre));
  }

  vigilarPagina(pagina: Page, nombre: string): void {
    pagina.on('dialog', async (d) => {
      const i = this.esperados.findIndex((e) => e.tipo === d.type() && e.mensaje.test(d.message()));
      if (i >= 0) {
        const [esperado] = this.esperados.splice(i, 1);
        this.aceptados.push(d.message());
        await d.accept(esperado?.respuesta).catch(() => undefined);
        return;
      }
      this.problemas.push(`[${nombre}] dialog ${d.type()} abierto: ${JSON.stringify(d.message())} (posible XSS)`);
      await d.dismiss().catch(() => undefined);
    });
    pagina.on('pageerror', (e) => this.problemas.push(`[${nombre}] excepción sin manejar: ${e.message}`));
    pagina.on('console', (m) => {
      if (m.type() !== 'error') return;
      if (esRecursoConError4xx(m.text())) return;
      if (this.consolaEsperada.some((r) => r.test(m.text()))) return;
      this.problemas.push(`[${nombre}] error de consola: ${m.text()}`);
    });
    pagina.on('response', (r) => {
      if (r.status() >= 500 && new URL(r.url()).pathname.startsWith('/api/')) {
        this.problemas.push(`[${nombre}] la API respondió ${r.status()}: ${r.request().method()} ${new URL(r.url()).pathname}`);
      }
    });
  }

  /** Para las llamadas directas a la API desde la prueba (sin navegador). */
  registrarRespuesta(metodo: string, url: string, status: number): void {
    if (status >= 500 && new URL(url).pathname.startsWith('/api/')) {
      this.problemas.push(`[api] la API respondió ${status}: ${metodo} ${new URL(url).pathname}`);
    }
  }
}

const RECURSO_4XX = /^Failed to load resource: the server responded with a status of 4\d\d\b/;

export function esRecursoConError4xx(texto: string): boolean {
  return RECURSO_4XX.test(texto);
}
