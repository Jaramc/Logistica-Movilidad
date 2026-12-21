/** Tipos de gasto: los mismos de la app de Power Apps. */
export const CATEGORIAS = ['Combustible', 'Peajes', 'Repuestos', 'Otros'] as const;

/** "¿Qué te dieron?": lo usa el lector de soportes (una factura trae QR de la DIAN; un tiquete de peaje, no). */
export const TIPOS_PAPEL = [
  { valor: 'FacturaElectronica', texto: 'Factura electrónica' },
  { valor: 'TiquetePeaje', texto: 'Tiquete de peaje' },
  { valor: 'ReciboPOS', texto: 'Recibo de datáfono' },
  { valor: 'ReciboInformal', texto: 'Recibo a mano' },
] as const;

export const PAPEL_POR_CATEGORIA: Record<string, string> = {
  Combustible: 'FacturaElectronica', Peajes: 'TiquetePeaje', Repuestos: 'FacturaElectronica', Otros: 'ReciboInformal',
};

export const MAXIMO_FOTOS = 4;
const TOPE_MB = 15;
const TIPOS_FOTO = new Set(['image/jpeg', 'image/png', 'image/webp']);

/** Revisa la foto antes de guardarla: el servidor rechaza HEIC y lo que pase de 15 MB. */
export function problemaDeFoto(archivo: File): string | null {
  const esHeic = /image\/hei[cf]/i.test(archivo.type) || /\.(heic|heif)$/i.test(archivo.name);
  if (esHeic) {
    return 'Esa foto está en formato HEIC y no la podemos recibir. Tómala con el botón "Tomar foto", o en el iPhone ve a Ajustes > Cámara > Formatos y elige "Más compatible".';
  }
  if (archivo.type && !TIPOS_FOTO.has(archivo.type)) return 'Solo se reciben fotos (JPG, PNG o WebP).';
  if (archivo.size > TOPE_MB * 1024 * 1024) return `La foto es muy pesada. Cada una puede pesar hasta ${TOPE_MB} MB.`;
  if (archivo.size === 0) return 'La foto llegó vacía. Tómala de nuevo.';
  return null;
}

export const TIPOS_NOVEDAD = [
  { valor: 'TrasladoFaltante', texto: 'Me falta un giro de la oficina' },
  { valor: 'Otro', texto: 'Otra novedad' },
] as const;
