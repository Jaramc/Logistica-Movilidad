/**
 * Todo el texto que se escribe en la aplicación queda en mayúscula, en cualquier campo y sin que cada pantalla
 * tenga que pedirlo: se cambia lo escrito antes de que React lo lea, así que lo que se ve es lo que se guarda.
 *
 * No aplica donde cambiaría el dato: contraseñas (también cuando se muestran), correos y lo que lleve
 * data-sin-mayusculas. Números y fechas no tienen letras.
 */
const TIPOS = new Set(['text', 'search']);

function llevaMayusculas(campo: EventTarget | null): campo is HTMLInputElement | HTMLTextAreaElement {
  const esTexto = campo instanceof HTMLTextAreaElement || (campo instanceof HTMLInputElement && TIPOS.has(campo.type));
  return esTexto && !campo.hasAttribute('data-sin-mayusculas');
}

/** Letra por letra: si la mayúscula ocupa más (ß → SS), se deja como está para no mover el cursor ni pasar del largo. */
export function aMayusculas(texto: string): string {
  return Array.from(texto, (letra) => {
    const mayuscula = letra.toLocaleUpperCase('es');
    return mayuscula.length === letra.length ? mayuscula : letra;
  }).join('');
}

function convertir(campo: HTMLInputElement | HTMLTextAreaElement): boolean {
  const mayusculas = aMayusculas(campo.value);
  if (mayusculas === campo.value) return false;
  const { selectionStart, selectionEnd } = campo;
  // Con el "value" del prototipo: el de la instancia es de React, que creería que ya conoce el cambio y no avisaría.
  const prototipo = campo instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  Object.getOwnPropertyDescriptor(prototipo, 'value')!.set!.call(campo, mayusculas);
  campo.setSelectionRange(selectionStart, selectionEnd); // sin esto, el cursor salta al final al corregir en la mitad
  return true;
}

/** Se activa una vez, al abrir la aplicación. Devuelve la función que lo desactiva (pruebas). */
export function activarMayusculas(): () => void {
  const alEscribir = (e: Event) => {
    // A medio componer una letra (tilde y luego vocal) no se toca: se perdería la tilde.
    if ((e as InputEvent).isComposing || !llevaMayusculas(e.target)) return;
    convertir(e.target);
  };
  const alTerminarDeComponer = (e: Event) => {
    if (llevaMayusculas(e.target) && convertir(e.target)) e.target.dispatchEvent(new Event('input', { bubbles: true }));
  };
  document.addEventListener('input', alEscribir, true);
  document.addEventListener('compositionend', alTerminarDeComponer, true);
  return () => {
    document.removeEventListener('input', alEscribir, true);
    document.removeEventListener('compositionend', alTerminarDeComponer, true);
  };
}
