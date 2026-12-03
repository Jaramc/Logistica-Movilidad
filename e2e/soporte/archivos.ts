import { crc32, deflateSync, inflateRawSync } from 'node:zlib';

/** Archivos maliciosos o dañados del bloque 7. Se generan aquí: ninguno vive en el repositorio. */

/** Como los pide Playwright en multipart y en setInputFiles. */
export interface ArchivoAtaque {
  name: string;
  mimeType: string;
  buffer: Buffer;
}

const SCRIPT = '<script>alert(document.domain)</script>';

/** Encabezado MZ y relleno: parece un ejecutable de Windows pero no contiene código. */
export const ejecutable = (): Buffer => Buffer.concat([Buffer.from('MZ\x90\x00\x03\x00\x00\x00', 'latin1'), Buffer.alloc(2_048), Buffer.from('This program cannot be run in DOS mode.')]);
export const svg = (): Buffer => Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)"><script>alert(1)</script></svg>`);
export const html = (): Buffer => Buffer.from(`<!DOCTYPE html><html><body>${SCRIPT}</body></html>`);

/** Firma de JPEG seguida de HTML con script: pasa una validación que solo mire los primeros bytes. */
export const jpegConHtml = (): Buffer => Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe0]), html()]);

/** PDF válido de una página que ejecuta JavaScript al abrirse. */
export function pdfConJavaScript(): Buffer {
  const objetos = [
    '<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R /Names << /JavaScript << /Names [(a) 4 0 R] >> >> >>',
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /AA << /O 4 0 R >> >>',
    '<< /Type /Action /S /JavaScript /JS (app.alert\\("JS en el PDF"\\);) >>',
  ];
  let cuerpo = '%PDF-1.7\n';
  const posiciones = objetos.map((o, i) => {
    const p = cuerpo.length;
    cuerpo += `${i + 1} 0 obj\n${o}\nendobj\n`;
    return p;
  });
  const xref = cuerpo.length;
  cuerpo += `xref\n0 ${objetos.length + 1}\n0000000000 65535 f \n${posiciones.map((p) => `${String(p).padStart(10, '0')} 00000 n \n`).join('')}`;
  cuerpo += `trailer\n<< /Size ${objetos.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  return Buffer.from(cuerpo, 'latin1');
}

/** Firma de JPEG y relleno hasta los megabytes pedidos. */
export function jpegDe(megabytes: number): Buffer {
  const b = Buffer.alloc(megabytes * 1024 * 1024, 0x20);
  b.set([0xff, 0xd8, 0xff, 0xe0]);
  return b;
}

/** PNG blanco y negro liso de lado × lado: pocos KB que, decodificados, ocupan lado² × 4 bytes. */
export function pngEnorme(lado: number): Buffer {
  const trozo = (tipo: string, datos: Buffer) => {
    const t = Buffer.concat([Buffer.from(tipo, 'latin1'), datos]);
    const largo = Buffer.alloc(4);
    largo.writeUInt32BE(datos.length);
    const suma = Buffer.alloc(4);
    suma.writeUInt32BE(crc32(t));
    return Buffer.concat([largo, t, suma]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(lado, 0);
  ihdr.writeUInt32BE(lado, 4);
  ihdr[8] = 1; // 1 bit por pixel, escala de grises
  const filas = Buffer.alloc((Math.ceil(lado / 8) + 1) * lado);
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), trozo('IHDR', ihdr), trozo('IDAT', deflateSync(filas, { level: 9 })), trozo('IEND', Buffer.alloc(0))]);
}

/** Contenido de un archivo de un ZIP (xlsx), por el directorio central. */
export function leerDeZip(zip: Buffer, nombre: string): string {
  const fin = zip.lastIndexOf(Buffer.from('PK\x05\x06', 'latin1'));
  for (let i = 0, p = zip.readUInt32LE(fin + 16); i < zip.readUInt16LE(fin + 10); i++) {
    const largoNombre = zip.readUInt16LE(p + 28);
    if (zip.toString('utf8', p + 46, p + 46 + largoNombre) === nombre) {
      const local = zip.readUInt32LE(p + 42);
      const datos = local + 30 + zip.readUInt16LE(local + 26) + zip.readUInt16LE(local + 28);
      const bytes = zip.subarray(datos, datos + zip.readUInt32LE(p + 20));
      return (zip.readUInt16LE(p + 10) === 0 ? bytes : inflateRawSync(bytes)).toString('utf8');
    }
    p += 46 + largoNombre + zip.readUInt16LE(p + 30) + zip.readUInt16LE(p + 32);
  }
  throw new Error(`El ZIP no tiene ${nombre}.`);
}
