/** Más de 15 dígitos ya no cabe exacto en un número de JavaScript (y supera cualquier tope del servidor). */
export const MAXIMO_DIGITOS = 15;

/** Agrupa los dígitos de a tres con punto, como se escriben los pesos en Colombia: 1590402 → "1.590.402". */
export function agruparMiles(digitos: string): string {
  return digitos.replace(/\B(?=(\d{3})+(?!\d))/g, '.');
}

export interface TextoFormateado {
  texto: string;
  cursor: number;
  numero: number;
}

/**
 * Formatea lo que hay en el campo mientras se escribe y calcula dónde debe quedar el cursor.
 * El cursor se ubica por la cantidad de dígitos que tenía a su izquierda, así no salta al final cuando
 * aparecen o desaparecen puntos. Devuelve null si el texto supera {@link MAXIMO_DIGITOS} dígitos.
 * Solo pesos enteros: los puntos que se escriban se ignoran (el formato los pone solo) y una coma marca
 * el fin de los pesos: lo que sigue son centavos y se descarta ("1.234,5" → 1.234). Así un decimal escrito
 * a mano nunca se convierte en más dígitos (diez veces el valor).
 */
export function formatearMientrasEscribe(crudo: string, cursor: number, permiteNegativos: boolean): TextoFormateado | null {
  const coma = crudo.indexOf(',');
  if (coma >= 0) {
    crudo = crudo.slice(0, coma);
    cursor = Math.min(cursor, coma);
  }
  // Un signo menos se muestra siempre; si el campo no admite negativos, el valor es 0 (no se invierte el signo).
  const negativo = crudo.trimStart().startsWith('-');
  let digitosAntes = crudo.slice(0, cursor).replace(/\D/g, '').length;
  let digitos = crudo.replace(/\D/g, '');

  const ceros = digitos.length - digitos.replace(/^0+/, '').length;
  if (ceros > 0) {
    digitos = digitos.slice(ceros);
    digitosAntes = Math.max(0, digitosAntes - ceros);
  }
  if (digitos.length > MAXIMO_DIGITOS) return null;

  const prefijo = negativo ? '-' : '';
  const texto = prefijo + agruparMiles(digitos);

  let nuevoCursor = prefijo.length;
  for (let vistos = 0; nuevoCursor < texto.length && vistos < digitosAntes; nuevoCursor++) {
    if (/\d/.test(texto[nuevoCursor]!)) vistos++;
  }

  const numero = !digitos || (negativo && !permiteNegativos) ? 0 : Number(digitos) * (negativo ? -1 : 1);
  return { texto, cursor: nuevoCursor, numero };
}
