import { describe, it, expect } from 'vitest';
import { problemaArchivo, problemaGrupo } from './validacionCarga';

const archivo = (nombre: string, tipo: string, bytes = 10) => new File([new Uint8Array(bytes)], nombre, { type: tipo });

describe('validación de la carga de soportes', () => {
  it('acepta JPG, PNG, WebP y PDF; rechaza HEIC y lo vacío', () => {
    for (const tipo of ['image/jpeg', 'image/png', 'image/webp', 'application/pdf']) expect(problemaArchivo(archivo('a', tipo))).toBeNull();
    expect(problemaArchivo(archivo('foto.heic', 'image/heic'))).toMatch(/JPG, PNG o WebP/);
    expect(problemaArchivo(archivo('vacio.jpg', 'image/jpeg', 0))).toMatch(/vacío/);
  });

  it('rechaza un archivo de más de 15 MB', () => {
    expect(problemaArchivo(archivo('grande.jpg', 'image/jpeg', 15 * 1024 * 1024 + 1))).toMatch(/15 MB/);
  });

  it('un soporte necesita archivos, valor y no más de 4 archivos ni 19 MB', () => {
    const uno = { archivo: archivo('a.jpg', 'image/jpeg') };
    expect(problemaGrupo({ archivos: [], valor: 1 })).toMatch(/al menos un archivo/);
    expect(problemaGrupo({ archivos: [uno], valor: 0 })).toMatch(/valor/);
    expect(problemaGrupo({ archivos: [uno, uno, uno, uno, uno], valor: 1 })).toMatch(/hasta 4/);
    const diez = { archivo: archivo('b.jpg', 'image/jpeg', 10 * 1024 * 1024) };
    expect(problemaGrupo({ archivos: [diez, diez], valor: 1 })).toMatch(/19 MB/);
    expect(problemaGrupo({ archivos: [uno], valor: 45_000 })).toBeNull();
  });
});
