const sinTildes = (texto: string) => texto.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

/** Los mismos requisitos que revisa el servidor (PoliticaClaveConductor); las palabras comunes las revisa él. */
export function requisitosClave(clave: string, cedula: string | null, nombre: string) {
  const limpia = sinTildes(clave);
  const partesNombre = sinTildes(nombre).split(/\s+/).filter((p) => p.length >= 4);
  return [
    { texto: 'Al menos 8 caracteres', cumple: clave.length >= 8 && clave.length <= 64 },
    { texto: 'Sin tu cédula', cumple: clave.length > 0 && (!cedula || !clave.includes(cedula)) },
    { texto: 'Máximo 4 números seguidos', cumple: clave.length > 0 && !/\d{5,}/.test(clave) },
    { texto: 'Sin tu nombre', cumple: clave.length > 0 && !partesNombre.some((p) => limpia.includes(p)) },
  ];
}
