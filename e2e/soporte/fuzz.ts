import type { APIResponse } from '@playwright/test';

/**
 * Mutaciones de un cuerpo JSON válido (bloque 6). Cada caso va como texto crudo: así se pueden mandar
 * JSON malformado y números que JavaScript no sabe serializar (1e309).
 */

export interface Caso {
  nombre: string;
  cuerpo: string;
  contentType?: string;
  /** true: el JSON o el tipo de un campo están mal; la única respuesta válida es 4xx. */
  invalido: boolean;
}

export type Json = null | boolean | number | string | Json[] | { [clave: string]: Json };
export type Cuerpo = { [clave: string]: Json };

/** Marcador que se reemplaza por texto crudo después de serializar. */
const CRUDO = '@@CRUDO@@';
const conCrudo = (cuerpo: Cuerpo, campo: string, crudo: string) =>
  JSON.stringify({ ...cuerpo, [campo]: CRUDO }).replace(JSON.stringify(CRUDO), crudo);

export function casosDeCuerpo(valido: Cuerpo): Caso[] {
  const base = JSON.stringify(valido);
  const casos: Caso[] = [
    ...(['{', '{"a":', '{"a":1,}', "{'a':1}", base.slice(0, -1), `${base}${base}`, '<xml/>', '\u0000', '[]', '[{}]', '42', '"texto"', 'true'] as const)
      .map((cuerpo) => ({ nombre: `cuerpo ${JSON.stringify(cuerpo.slice(0, 20))}`, cuerpo, invalido: true })),
    { nombre: 'arreglo donde va un objeto', cuerpo: `[${base}]`, invalido: true },
    { nombre: '300 niveles de anidación', cuerpo: '{"a":'.repeat(300) + '1' + '}'.repeat(300), invalido: true },
    { nombre: 'text/plain', cuerpo: base, contentType: 'text/plain', invalido: true },
    { nombre: 'application/xml', cuerpo: '<a/>', contentType: 'application/xml', invalido: true },
    { nombre: 'cuerpo vacío', cuerpo: '', invalido: false },
    { nombre: 'null', cuerpo: 'null', invalido: false },
    { nombre: 'objeto vacío', cuerpo: '{}', invalido: false },
    { nombre: 'todo en null', cuerpo: JSON.stringify(Object.fromEntries(Object.keys(valido).map((k) => [k, null]))), invalido: false },
    {
      nombre: 'campos extra',
      cuerpo: `{"__proto__":{"rol":"Administrador"},"constructor":{"prototype":{}},"id":1,"estado":"Saldado","saldo":999,"creadoPorUsuarioId":"x","$type":"System.IO.FileInfo",${base.slice(1)}`,
      invalido: false,
    },
  ];
  for (const [campo, valor] of Object.entries(valido)) {
    const con = (v: Json) => JSON.stringify({ ...valido, [campo]: v });
    const agregar = (nombre: string, cuerpo: string, invalido = false) => casos.push({ nombre: `${campo}: ${nombre}`, cuerpo, invalido });
    const { [campo]: _quitado, ...sin } = valido;
    agregar('falta', JSON.stringify(sin));
    agregar('null', con(null));
    agregar('objeto', con({ a: 1 }), true);
    if (Array.isArray(valor)) {
      agregar('texto', con('x'), true);
      agregar('vacío', con([]));
      agregar('con null adentro', con([null]));
      agregar('con números adentro', con([1, 2]), true);
      agregar('con objetos vacíos', con([{}]));
      agregar('1.000 elementos', con(Array.from({ length: 1_000 }, () => valor[0] ?? null)));
      continue;
    }
    agregar('arreglo', con([valor]), true);
    if (typeof valor === 'number') {
      agregar('texto', con('abc'), true);
      agregar('booleano', con(true), true);
      for (const crudo of ['1e309', '-1e309', 'NaN', 'Infinity', '01', '1,5', '99999999999999999999999999999999999999']) agregar(crudo, conCrudo(valido, campo, crudo), true);
      for (const n of [-1, 0, 0.001, 1e13, 2147483647]) agregar(String(n), con(n));
    } else {
      agregar('número', con(123), true);
      agregar('booleano', con(false), true);
      for (const [nombre, texto] of TEXTOS_RAROS) agregar(nombre, con(texto));
    }
  }
  return casos;
}

/** Textos de las pruebas de formularios y del fuzz. Sin el NUL, que es un hallazgo aparte (H18). */
export const TEXTOS_RAROS: readonly (readonly [string, string])[] = [
  ['vacío', ''],
  ['solo espacios', '   \t  '],
  ['10.000 caracteres', 'A'.repeat(10_000)],
  ['emojis', '🚛💥👩‍👩‍👧'],
  ['tildes y ñ', 'ÑANDÚ áéíóú pingüino'],
  ['derecha a izquierda', '‮مرحبا‬ abc'],
  ['caracteres de control', 'a\u0001\u0007\u001b[31mb\u007f'],
  ['forma de SQL', "'; DROP TABLE viajes; --"],
  ['sustituto suelto', 'a\uD800b'],
  ['número en texto', '1'],
  ['fecha imposible', '2026-02-31'],
  ['año 1', '0001-01-01'],
  ['año 9999', '9999-12-31'],
  ['plantilla', '{{7*7}} ${7*7} %s %n'],
  ['html', '<img src=x onerror=alert(1)>'],
];

const DETALLES_INTERNOS =
  /\bat [\w.]+\(|Npgsql|Exception|EntityFramework|\bSELECT\b|\bINSERT\b|\brelation\b|constraint|\bck_\w+|\bpk_\w+|\bfk_\w+|System\.|LogisticaBackend|\/Users\/|\.cs:line|SqlState|22021|JsonPath|LineNumber/;

/** Lo que está mal en una respuesta de error (o null). Los 4xx deben ser ProblemDetails sin detalles internos. */
export async function problemaDeRespuesta(r: APIResponse, invalido: boolean): Promise<string | null> {
  const estado = r.status();
  const texto = await r.text();
  if (estado >= 500) return `${estado}`;
  if (estado < 400) return invalido ? `${estado} con un cuerpo inválido` : null;
  // El Content-Type (application/json en vez de application/problem+json) es H16 (entradas.spec.ts): aquí se revisa el cuerpo.
  if (!(r.headers()['content-type'] ?? '').includes('json')) return `${estado} sin ProblemDetails`;
  const cuerpo = JSON.parse(texto) as { title?: string; status?: number; traceId?: string };
  if (!cuerpo.title || cuerpo.status !== estado || !cuerpo.traceId) return `${estado} con un ProblemDetails incompleto`;
  // Los mensajes propios pueden citar lo que escribió el usuario: se busca en lo demás.
  // El traceId es hexadecimal al azar y a veces contiene 22021: no cuenta.
  return DETALLES_INTERNOS.test(texto.replace(cuerpo.traceId, '')) ? `${estado} con detalles internos: ${texto.slice(0, 200)}` : null;
}
