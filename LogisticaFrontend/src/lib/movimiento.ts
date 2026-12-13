import { useEffect, useRef, useState } from 'react';

/** Cuánto tarda en salir lo que se cierra (como --animate-salir en index.css). */
export const MS_SALIDA = 150;
const MS_CONTADOR = 400;

/** true si el usuario pidió menos movimiento (o el entorno no lo sabe decir, como en las pruebas unitarias). */
export const sinMovimiento = () =>
  typeof window.matchMedia !== 'function' || window.matchMedia('(prefers-reduced-motion: reduce)').matches;

/** Veces que el valor cambió desde que se mostró. Sirve de key para repetir una animación solo cuando hay un cambio. */
export function useCambios(valor: unknown): number {
  const [previo, setPrevio] = useState(valor);
  const [cambios, setCambios] = useState(0);
  if (valor !== previo) {
    setPrevio(valor);
    setCambios(cambios + 1);
  }
  return cambios;
}

/** Al cambiar, el número recorre los valores intermedios. La primera vez muestra el valor real, sin contar desde cero. */
export function useNumeroAnimado(valor: number): number {
  const [mostrado, setMostrado] = useState(valor);
  const actual = useRef(valor);

  useEffect(() => {
    const desde = actual.current;
    if (desde === valor) return;
    if (sinMovimiento()) {
      actual.current = valor;
      return;
    }
    const inicio = performance.now();
    let cuadro = requestAnimationFrame(function paso(ahora) {
      const avance = Math.min(1, Math.max(0, (ahora - inicio) / MS_CONTADOR));
      actual.current = avance === 1 ? valor : Math.round(desde + (valor - desde) * (1 - (1 - avance) ** 3));
      setMostrado(actual.current);
      if (avance < 1) cuadro = requestAnimationFrame(paso);
    });
    return () => cancelAnimationFrame(cuadro);
  }, [valor]);

  return sinMovimiento() ? valor : mostrado;
}

/** Más de estas filas que se van juntas es un cambio de filtro o de página: se quitan de una vez. */
const MAXIMO_SALIENDO = 3;

/** La lista más lo que acaba de salir de ella, que se queda un instante para despedirse. */
export function useConSalida<T>(items: T[], clave: (item: T) => string | number): { item: T; saliendo: boolean }[] {
  const [previos, setPrevios] = useState(items);
  const [idos, setIdos] = useState<{ item: T; indice: number }[]>([]);

  if (items !== previos && (items.length > 0 || previos.length > 0)) {
    setPrevios(items);
    const presentes = new Set(items.map(clave));
    const salen = previos.flatMap((item, indice) => (presentes.has(clave(item)) ? [] : [{ item, indice }]));
    if (salen.length > 0) setIdos(salen.length <= MAXIMO_SALIENDO && !sinMovimiento() ? salen : []);
    else if (idos.some((i) => presentes.has(clave(i.item)))) setIdos([]);
  }

  useEffect(() => {
    if (idos.length === 0) return;
    const espera = setTimeout(() => setIdos([]), MS_SALIDA);
    return () => clearTimeout(espera);
  }, [idos]);

  const filas = items.map((item) => ({ item, saliendo: false }));
  for (const { item, indice } of idos) filas.splice(indice, 0, { item, saliendo: true });
  return filas;
}
