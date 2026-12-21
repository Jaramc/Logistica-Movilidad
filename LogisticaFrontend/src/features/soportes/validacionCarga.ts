import { MAXIMO_ARCHIVOS, TAMANO_MAXIMO_ARCHIVO, TAMANO_MAXIMO_ENVIO, TIPOS_ARCHIVO } from './soportesApi';

const mb = (bytes: number) => `${(bytes / (1024 * 1024)).toLocaleString('es-CO', { maximumFractionDigits: 1 })} MB`;

/** Por qué no se puede agregar el archivo, o null si se puede. */
export function problemaArchivo(archivo: File): string | null {
  if (!TIPOS_ARCHIVO.includes(archivo.type)) {
    return `${archivo.name}: solo se aceptan fotos JPG, PNG o WebP y documentos PDF.`;
  }
  if (archivo.size === 0) return `${archivo.name} está vacío.`;
  if (archivo.size > TAMANO_MAXIMO_ARCHIVO) return `${archivo.name} pesa ${mb(archivo.size)}: cada archivo puede pesar hasta 15 MB.`;
  return null;
}

/** Por qué no se puede cargar el soporte tal como está, o null. */
export function problemaGrupo(g: { archivos: { archivo: File }[]; valor: number }): string | null {
  if (g.archivos.length === 0) return 'Agregue al menos un archivo.';
  if (g.archivos.length > MAXIMO_ARCHIVOS) return `Un soporte puede tener hasta ${MAXIMO_ARCHIVOS} archivos.`;
  const total = g.archivos.reduce((s, a) => s + a.archivo.size, 0);
  if (total > TAMANO_MAXIMO_ENVIO) return `Entre todos sus archivos pesan ${mb(total)}: el máximo es 19 MB por soporte.`;
  if (!(g.valor > 0)) return 'Escriba el valor que declaró el conductor.';
  return null;
}
