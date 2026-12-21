/**
 * Lo que convierte /conductor/ en una app instalable: el manifest, el ícono para el iPhone y el service worker.
 * Solo se agregan en las rutas del conductor: el panel no es instalable ni tiene service worker.
 * Todo es del mismo origen, así que cabe en la CSP ('self'); no se agrega nada en línea.
 */
export const ALCANCE = '/conductor/';
export const MANIFEST = '/manifest-conductor.webmanifest';
export const SERVICE_WORKER = '/sw-conductor.js';

export const esRutaDelConductor = (ruta: string) => ruta === '/conductor' || ruta.startsWith(ALCANCE);

function enlace(rel: string, href: string, extra: Record<string, string> = {}) {
  const link = document.createElement('link');
  link.rel = rel;
  link.href = href;
  Object.entries(extra).forEach(([k, v]) => link.setAttribute(k, v));
  document.head.appendChild(link);
}

function meta(name: string, content: string) {
  const m = document.createElement('meta');
  m.name = name;
  m.content = content;
  document.head.appendChild(m);
}

export function prepararAppConductor(): void {
  if (window.location.pathname === '/conductor') window.history.replaceState(null, '', ALCANCE);
  document.title = 'Viajes Conductores';
  enlace('manifest', MANIFEST);
  enlace('apple-touch-icon', '/conductor-icono-180.png');
  meta('theme-color', '#0f172a');
  meta('apple-mobile-web-app-title', 'Viajes Conductores');
  meta('mobile-web-app-capable', 'yes');
  if (import.meta.env.PROD && 'serviceWorker' in navigator) {
    window.addEventListener('load', () => {
      navigator.serviceWorker.register(SERVICE_WORKER, { scope: ALCANCE }).catch(() => {
        // Sin service worker la app igual funciona con señal; la cola de envíos vive en IndexedDB, no en él.
      });
    });
  }
}
