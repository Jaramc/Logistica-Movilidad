/**
 * Temporada de fiestas: entre qué fechas se muestra el saludo al iniciar sesión.
 * Configurable al compilar con VITE_FESTEJO_DESDE y VITE_FESTEJO_HASTA en formato MM-DD
 * (por defecto del 1 de diciembre al 6 de enero). VITE_FESTEJO_DESDE=apagado lo desactiva.
 */
export const DESDE_POR_DEFECTO = '12-01';
export const HASTA_POR_DEFECTO = '01-06';

const MARCA = 'logistica-recien-entro';

function aDiaDelAno(mmdd: string): number | null {
  const m = /^(\d{2})-(\d{2})$/.exec(mmdd.trim());
  if (!m) return null;
  const mes = Number(m[1]);
  const dia = Number(m[2]);
  if (mes < 1 || mes > 12 || dia < 1 || dia > 31) return null;
  return mes * 100 + dia;
}

/** true si la fecha cae en la temporada. Si "desde" es mayor que "hasta", la temporada cruza el año. */
export function estaEnTemporada(fecha: Date, desde = DESDE_POR_DEFECTO, hasta = HASTA_POR_DEFECTO): boolean {
  const inicio = aDiaDelAno(desde);
  const fin = aDiaDelAno(hasta);
  if (inicio === null || fin === null) return false;
  const hoy = (fecha.getMonth() + 1) * 100 + fecha.getDate();
  return inicio <= fin ? hoy >= inicio && hoy <= fin : hoy >= inicio || hoy <= fin;
}

export function temporadaConfigurada(fecha = new Date()): boolean {
  const desde = import.meta.env.VITE_FESTEJO_DESDE ?? DESDE_POR_DEFECTO;
  const hasta = import.meta.env.VITE_FESTEJO_HASTA ?? HASTA_POR_DEFECTO;
  return estaEnTemporada(fecha, desde, hasta);
}

/** Lo llama el inicio de sesión justo cuando termina bien. */
export function marcarInicioDeSesion(): void {
  try {
    sessionStorage.setItem(MARCA, '1');
  } catch {
    /* sin almacenamiento (modo privado estricto): simplemente no hay saludo */
  }
}

/** true si se acaba de iniciar sesión (la marca se borra con {@link olvidarInicioDeSesion}). */
export function hayInicioDeSesionReciente(): boolean {
  try {
    return sessionStorage.getItem(MARCA) === '1';
  } catch {
    return false;
  }
}

/** Borra la marca: recargar la página no repite el saludo. */
export function olvidarInicioDeSesion(): void {
  try {
    sessionStorage.removeItem(MARCA);
  } catch {
    /* nada que borrar */
  }
}
