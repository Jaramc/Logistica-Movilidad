/** Cuentas para encuadrar la foto de perfil en un cuadrado. Todo en unidades del lado del cuadrado (0 a 1). */

export interface Medidas { ancho: number; alto: number }

/** `zoom` 1 = la foto llena el cuadrado. `x`, `y` = cuánto se corrió el centro de la foto respecto al del cuadrado. */
export interface Encuadre { zoom: number; x: number; y: number }

export const INICIAL: Encuadre = { zoom: 1, x: 0, y: 0 };
export const ZOOM_MAXIMO = 4;

/** Alejar llega hasta que la foto se ve completa (con franjas blancas si no es cuadrada). */
export const zoomMinimo = ({ ancho, alto }: Medidas): number => Math.min(ancho, alto) / Math.max(ancho, alto);

function tamano({ ancho, alto }: Medidas, zoom: number): Medidas {
  const menor = Math.min(ancho, alto);
  return { ancho: (ancho / menor) * zoom, alto: (alto / menor) * zoom };
}

const entre = (valor: number, minimo: number, maximo: number) => Math.min(maximo, Math.max(minimo, valor));

/** Deja el zoom y la posición dentro de lo posible: la foto no se sale del cuadrado; si no lo llena, queda centrada. */
export function ajustar(medidas: Medidas, { zoom, x, y }: Encuadre): Encuadre {
  const z = entre(zoom, zoomMinimo(medidas), ZOOM_MAXIMO);
  const { ancho, alto } = tamano(medidas, z);
  const topeX = Math.max(0, (ancho - 1) / 2);
  const topeY = Math.max(0, (alto - 1) / 2);
  return { zoom: z, x: entre(x, -topeX, topeX), y: entre(y, -topeY, topeY) };
}

/** Cambia el zoom sin que se mueva lo que está en el centro. */
export function acercar(medidas: Medidas, e: Encuadre, zoom: number): Encuadre {
  const z = entre(zoom, zoomMinimo(medidas), ZOOM_MAXIMO);
  return ajustar(medidas, { zoom: z, x: (e.x * z) / e.zoom, y: (e.y * z) / e.zoom });
}

/** Dónde se dibuja la foto en un lienzo cuadrado de `lado` pixeles. */
export function rectangulo(medidas: Medidas, e: Encuadre, lado: number) {
  const { ancho, alto } = tamano(medidas, e.zoom);
  return { x: (0.5 + e.x - ancho / 2) * lado, y: (0.5 + e.y - alto / 2) * lado, ancho: ancho * lado, alto: alto * lado };
}
