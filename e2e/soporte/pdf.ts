import { inflateRawSync } from 'node:zlib';

/**
 * Lector mínimo de los PDF del expediente (PDFsharp: flujos Flate, fuentes WinAnsi y Type0 con ToUnicode). Solo
 * para las pruebas: saca el texto en el orden en que se dibuja y los objetos, para buscar acciones.
 */
export function leerPdf(pdf: Buffer): { texto: string; objetos: string } {
  const crudo = pdf.toString('latin1');
  const objetos = new Map<string, { dic: string; flujo: string | null }>();
  for (const m of crudo.matchAll(/(\d+) 0 obj\b([\s\S]*?)endobj/g)) {
    const cuerpo = m[2]!;
    const i = cuerpo.search(/stream\r?\n/);
    if (i < 0) { objetos.set(m[1]!, { dic: cuerpo, flujo: null }); continue; }
    const dic = cuerpo.slice(0, i);
    const inicio = i + (cuerpo.startsWith('stream\r\n', i) ? 8 : 7);
    const bytes = Buffer.from(cuerpo.slice(inicio, cuerpo.lastIndexOf('endstream')), 'latin1');
    let flujo = '';
    // Sin la cabecera zlib: PDFsharp no escribe la suma Adler del final.
    try { flujo = dic.includes('/FlateDecode') ? inflateRawSync(bytes.subarray(2), { finishFlush: 2 }).toString('latin1') : bytes.toString('latin1'); } catch { /* imagen u otro filtro */ }
    objetos.set(m[1]!, { dic, flujo });
  }

  const unicode = (hex: string) => Buffer.from(hex, 'hex').swap16().toString('utf16le');
  const mapa = (cmap: string) => {
    const t = new Map<number, string>();
    for (const b of cmap.matchAll(/beginbfchar([\s\S]*?)endbfchar/g))
      for (const l of b[1]!.matchAll(/<(\w+)>\s*<(\w+)>/g)) t.set(parseInt(l[1]!, 16), unicode(l[2]!));
    for (const b of cmap.matchAll(/beginbfrange([\s\S]*?)endbfrange/g))
      for (const l of b[1]!.matchAll(/<(\w+)>\s*<(\w+)>\s*<(\w+)>/g))
        for (let c = parseInt(l[1]!, 16), k = 0; c <= parseInt(l[2]!, 16); c++, k++) t.set(c, String.fromCharCode(parseInt(l[3]!, 16) + k));
    return t;
  };

  let texto = '';
  for (const { dic } of objetos.values()) {
    if (!/\/Type\s*\/Page\b/.test(dic)) continue;
    let recursos = dic;
    const ref = dic.match(/\/Resources\s+(\d+) 0 R/);
    if (ref) recursos = objetos.get(ref[1]!)!.dic;
    const refFuentes = recursos.match(/\/Font\s+(\d+) 0 R/);
    const dicFuentes = refFuentes ? objetos.get(refFuentes[1]!)!.dic : (recursos.match(/\/Font\s*<<([\s\S]*?)>>/)?.[1] ?? '');
    const fuentes = new Map<string, Map<number, string>>();
    for (const f of dicFuentes.matchAll(/\/(\w+)\s+(\d+) 0 R/g)) {
      const toUnicode = objetos.get(f[2]!)?.dic.match(/\/ToUnicode\s+(\d+) 0 R/);
      if (toUnicode) fuentes.set(f[1]!, mapa(objetos.get(toUnicode[1]!)!.flujo ?? ''));
    }
    const contenidos = dic.match(/\/Contents\s*(\[[^\]]*\]|\d+ 0 R)/)?.[1] ?? '';
    for (const c of contenidos.matchAll(/(\d+) 0 R/g)) {
      let fuente = new Map<number, string>();
      for (const t of (objetos.get(c[1]!)?.flujo ?? '').matchAll(/\/(\w+)\s+[-\d.]+\s+Tf|<([0-9A-Fa-f]+)>\s*Tj|\(((?:\\[\s\S]|[^\\()])*)\)\s*Tj/g)) {
        if (t[1]) fuente = fuentes.get(t[1]) ?? new Map();
        else if (t[3] !== undefined) {
          texto += t[3].replace(/\\([0-7]{1,3}|[\s\S])/g, (_, e: string) => (/^[0-7]/.test(e) ? String.fromCharCode(parseInt(e, 8)) : e));
        }
        else texto += (t[2]!.match(/.{4}/g) ?? []).map((h) => fuente.get(parseInt(h, 16)) ?? '�').join('');
      }
    }
  }
  return { texto, objetos: [...objetos.values()].map((o) => o.dic).join('\n') };
}
