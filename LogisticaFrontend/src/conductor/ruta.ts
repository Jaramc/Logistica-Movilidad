import { useEffect, useState } from 'react';

/**
 * Rutas de la app del conductor, todas bajo /conductor/ (el alcance de la PWA). Un enrutador mínimo con la History
 * API: sin dependencias y sin cargar nada del panel.
 */
export type Ruta =
  | { nombre: 'inicio' }
  | { nombre: 'viajes' }
  | { nombre: 'viaje'; id: number }
  | { nombre: 'abrir-viaje' }
  | { nombre: 'gasto'; viajeId: number }
  | { nombre: 'novedad'; viajeId?: number }
  | { nombre: 'perfil' }
  | { nombre: 'no-encontrado' };

export const BASE = '/conductor/';

export function leerRuta(ruta: string): Ruta {
  const partes = ruta.replace(/^\/conductor\/?/, '').split('/').filter(Boolean);
  const id = (texto?: string) => (texto && /^\d{1,9}$/.test(texto) ? Number(texto) : null);
  if (partes.length === 0) return { nombre: 'inicio' };
  const [primera, segunda, tercera] = partes;
  if (primera === 'viajes' && partes.length === 1) return { nombre: 'viajes' };
  if (primera === 'viajes' && partes.length === 2 && id(segunda) !== null) return { nombre: 'viaje', id: id(segunda)! };
  if (primera === 'viajes' && partes.length === 3 && tercera === 'gasto' && id(segunda) !== null) {
    return { nombre: 'gasto', viajeId: id(segunda)! };
  }
  if (primera === 'abrir-viaje' && partes.length === 1) return { nombre: 'abrir-viaje' };
  if (primera === 'novedad' && partes.length === 1) {
    const viaje = id(new URLSearchParams(window.location.search).get('viaje') ?? undefined);
    return viaje === null ? { nombre: 'novedad' } : { nombre: 'novedad', viajeId: viaje };
  }
  if (primera === 'perfil' && partes.length === 1) return { nombre: 'perfil' };
  return { nombre: 'no-encontrado' };
}

export function urlDe(ruta: Ruta): string {
  switch (ruta.nombre) {
    case 'inicio': return BASE;
    case 'viajes': return `${BASE}viajes`;
    case 'viaje': return `${BASE}viajes/${ruta.id}`;
    case 'gasto': return `${BASE}viajes/${ruta.viajeId}/gasto`;
    case 'abrir-viaje': return `${BASE}abrir-viaje`;
    case 'novedad': return ruta.viajeId ? `${BASE}novedad?viaje=${ruta.viajeId}` : `${BASE}novedad`;
    case 'perfil': return `${BASE}perfil`;
    case 'no-encontrado': return BASE;
  }
}

const EVENTO = 'conductor:navegar';
let visitas = 0;

export function navegar(ruta: Ruta, reemplazar = false): void {
  const url = urlDe(ruta);
  if (reemplazar) window.history.replaceState(null, '', url);
  else window.history.pushState(null, '', url);
  visitas++;
  window.dispatchEvent(new Event(EVENTO));
  window.scrollTo({ top: 0 });
}

/**
 * La ruta actual y un número de visita que cambia con cada navegación, aunque se vuelva a la misma URL (así
 * "Agregar otro gasto" arranca con el formulario limpio).
 */
export function useRuta(): { ruta: Ruta; visita: number } {
  const leer = () => ({ ruta: leerRuta(window.location.pathname), visita: visitas });
  const [estado, setEstado] = useState(leer);
  useEffect(() => {
    const actualizar = () => setEstado(leer());
    window.addEventListener('popstate', actualizar);
    window.addEventListener(EVENTO, actualizar);
    return () => {
      window.removeEventListener('popstate', actualizar);
      window.removeEventListener(EVENTO, actualizar);
    };
  }, []);
  return estado;
}
