import { expect, type APIResponse, type Locator, type Page } from '@playwright/test';
import type { Guardias } from './guardias';

export type VistaPanel = 'Viajes' | 'Conductores' | 'Vehículos' | 'Historial' | 'Reportes' | 'Usuarios' | 'Elementos detenidos' | 'Auditoría' | 'Mi cuenta';

/** Cambia de vista con el menú principal (el panel no tiene rutas en la URL). */
export async function irA(pagina: Page, vista: VistaPanel): Promise<void> {
  await pagina.getByRole('navigation', { name: 'Menú principal' }).getByRole('button', { name: vista, exact: true }).click();
}

/** Fila de una tabla que contiene el texto. */
export function fila(pagina: Page | Locator, texto: string | RegExp): Locator {
  return pagina.getByRole('row').filter({ hasText: texto });
}

/** En la bandeja de Viajes, abre el detalle del viaje de esa placa. */
export async function abrirDetalleViaje(pagina: Page, placa: string): Promise<void> {
  await irA(pagina, 'Viajes');
  await fila(pagina, placa).getByRole('button', { name: 'Ver' }).click();
  await expect(pagina.getByRole('tablist', { name: 'Secciones del viaje' })).toBeVisible();
}

export async function pestana(pagina: Page, nombre: 'Resumen' | 'Soportes' | 'Conciliación' | 'Alertas'): Promise<void> {
  await pagina.getByRole('tablist', { name: 'Secciones del viaje' }).getByRole('tab', { name: nombre }).click();
}

/**
 * La API del panel con la sesión de la página (mismas cookies) y el token CSRF, como la llama el
 * frontend. Para verificar lo que quedó guardado y para los atajos que la interfaz no ofrece.
 * Las respuestas 5xx se registran en los guardias.
 */
export class ApiPanel {
  constructor(
    private readonly pagina: Page,
    private readonly guardias: Guardias,
  ) {}

  private async csrf(): Promise<string> {
    const buscar = async () => (await this.pagina.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value;
    let token = await buscar();
    if (!token) {
      await this.pagina.request.get('/api/auth/antiforgery');
      token = await buscar();
    }
    if (!token) throw new Error('No hay cookie XSRF-TOKEN.');
    return token;
  }

  private registrar(metodo: string, r: APIResponse): APIResponse {
    this.guardias.registrarRespuesta(metodo, r.url(), r.status());
    return r;
  }

  async get(ruta: string): Promise<APIResponse> {
    return this.registrar('GET', await this.pagina.request.get(ruta));
  }

  async enviar(metodo: 'POST' | 'PUT' | 'DELETE', ruta: string, cuerpo?: unknown): Promise<APIResponse> {
    const r = await this.pagina.request.fetch(ruta, {
      method: metodo,
      data: cuerpo ?? {},
      // Como el frontend (H39): una clave de idempotencia nueva por envío.
      headers: { 'X-XSRF-TOKEN': await this.csrf(), 'Idempotency-Key': crypto.randomUUID() },
    });
    return this.registrar(metodo, r);
  }

  /** GET que debe responder 200; devuelve el JSON. */
  async json<T = any>(ruta: string): Promise<T> {
    const r = await this.get(ruta);
    expect(r.status(), `GET ${ruta}: ${await r.text()}`).toBe(200);
    return (await r.json()) as T;
  }
}

/**
 * Escribe un monto en un MoneyInput como una persona: clic, esperar a que muestre el número sin
 * formato (lo cambia al recibir el foco), seleccionar todo y escribir. fill() directo compite con
 * ese cambio y puede dejar el texto pegado al anterior (hallazgo H05). Ni así es seguro a la velocidad
 * de la prueba: se comprueba lo que quedó y, si se perdió, se escribe otra vez. H05 tiene su propia prueba.
 */
export async function llenarMonto(campo: Locator, valor: number): Promise<void> {
  await expect(async () => {
    await campo.click();
    await expect(campo).toHaveValue(/^[\d.,-]*$/);
    await campo.press('ControlOrMeta+a');
    await campo.pressSequentially(String(valor));
    await campo.blur();
    await campo.page().waitForTimeout(20);
    expect((await campo.inputValue()).replace(/\D/g, '')).toBe(valor === 0 ? '' : String(valor));
  }).toPass({ timeout: 10_000 });
}
