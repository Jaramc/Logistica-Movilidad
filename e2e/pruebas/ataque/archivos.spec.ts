import type { APIResponse } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import {
  ejecutable, html, jpegConHtml, jpegDe, jpegLiso, leerDeZip, pdfConJavaScript, pngEnorme, svg, type ArchivoAtaque,
} from '../../soporte/archivos';
import { reiniciarBackend } from '../../soporte/backend';
import type { ClienteHttp } from '../../soporte/clienteHttp';
import { Conductor } from '../../soporte/conductor';
import { ESTADO } from '../../soporte/entorno';
import { aprobarViaje, prepararViajeDeApp, sesionApi } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { problemaDeRespuesta } from '../../soporte/fuzz';
import { Guardias } from '../../soporte/guardias';

/**
 * Bloque 7: archivos maliciosos o dañados subidos como planilla, llegados como adjuntos del falso de
 * SharePoint y al descargarlos. @api: no usa navegador (la parte con navegador está en archivos-panel).
 */

test.use({ semillaPorPrueba: true });

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

async function extraer(cliente: ClienteHttp, archivo: ArchivoAtaque): Promise<APIResponse> {
  return cliente.http.post('/api/Planillas/extraer', {
    multipart: { file: archivo }, headers: { 'X-XSRF-TOKEN': (await cliente.cookie('XSRF-TOKEN'))! },
  });
}

const jpg = (buffer: Buffer, nombre = 'foto.jpg'): ArchivoAtaque => ({ name: nombre, mimeType: 'image/jpeg', buffer });

const subir = (c: Conductor, viaje: number, nombre: string, contenido: Buffer) =>
  c.subirSoporte({ viaje, tipo: 'ReciboPOS', valor: 1_000, categoria: 'OTROS', nombreArchivo: nombre, base64: contenido.toString('base64') });

interface SoporteLeido { id: number; estado: string; marcas: unknown[]; archivos: { url: string; nombreArchivo: string; contentType: string }[] }

async function soportesDe(admin: ClienteHttp, placa: string): Promise<{ viajeId: number; soportes: SoporteLeido[] }> {
  const viajeId = (await (await admin.get(`/api/viajes?placa=${placa}`)).json()).items[0].id as number;
  return { viajeId, soportes: (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes };
}

test('planilla: ejecutable, SVG, HTML, vacío o extensión falsa se rechazan con un mensaje claro', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const planilla = await api.archivo('planilla_01.jpg');
  const casos: [string, ArchivoAtaque, RegExp][] = [
    ['ejecutable .jpg', jpg(ejecutable()), /no coincide con la firma/],
    ['SVG', { ...jpg(svg(), 'x.svg'), mimeType: 'image/svg+xml' }, /PDF, JPEG o PNG/],
    ['SVG .jpg', jpg(svg()), /no coincide con la firma/],
    ['HTML', { ...jpg(html(), 'x.html'), mimeType: 'text/html' }, /PDF, JPEG o PNG/],
    ['HTML .pdf', { ...jpg(html(), 'x.pdf'), mimeType: 'application/pdf' }, /no coincide con la firma/],
    ['0 bytes', jpg(Buffer.alloc(0)), /vacío/],
    ['doble extensión', jpg(planilla, 'planilla.jpg.exe'), /extensión/],
    ['sin extensión', jpg(planilla, 'planilla'), /extensión/],
  ];
  for (const [nombre, archivo, mensaje] of casos) {
    const r = await extraer(admin, archivo);
    expect(r.status(), nombre).toBe(415);
    expect((await r.json()).detail, nombre).toMatch(mensaje);
    expect(await problemaDeRespuesta(r, true), nombre).toBeNull();
  }
  // El nombre nunca se usa como ruta.
  expect((await extraer(admin, jpg(planilla, '../../../../tmp/e2e-escape.jpg'))).status()).toBe(200);
  await admin.cerrar();
});

test('adjuntos de la app: un archivo no válido se rechaza con aviso y no frena a los demás', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  const malos: [string, Buffer][] = [
    ['exe.jpg', ejecutable()], ['a.svg', svg()], ['b.jpg', svg()], ['c.html', html()], ['vacio.jpg', Buffer.alloc(0)], ['grande.jpg', jpegDe(20)],
  ];
  const rechazados: [string, number][] = [];
  for (const [nombre, contenido] of malos) {
    const id = await api.crear('Soportes', c.oid, { ViajeLookupId: viaje, Tipo: 'ReciboPOS', ValorConductor: 1_000, Categoria: 'OTROS' });
    await api.adjuntar('Soportes', id, { nombre, base64: contenido.toString('base64') });
    await c.marcarListo(id);
    rechazados.push([nombre, id]);
  }
  const bueno = await c.subirSoporte({ viaje, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
  expect((await api.sincronizar()).ejecutado).toBe(true);
  for (const [nombre, id] of rechazados) {
    const { campos } = await api.elemento('Soportes', id);
    expect(campos.EstadoSistema, nombre).toBe('Rechazado');
    expect(campos.MotivoRechazo, nombre).toBe('La foto no es válida. Usa JPG, PNG, HEIC o PDF de hasta 15 MB.');
  }
  expect((await api.elemento('Soportes', bueno)).campos.EstadoSistema).toBe('Leido');
  expect((await soportesDe(admin, 'EEA101')).soportes).toHaveLength(1);

  // Lo mismo con la foto de la planilla: el viaje sigue abierto hasta que llegue una válida.
  await api.adjuntar('Viajes', viaje, { nombre: 'x.html', base64: html().toString('base64'), autor: c.oid });
  await api.adjuntar('Viajes', viaje, { nombre: 'x.jpg', base64: jpegDe(20).toString('base64'), autor: c.oid });
  await c.editar('Viajes', viaje, { EstadoApp: 'EnviadoARevision' });
  await api.sincronizar();
  const { campos } = await api.elemento('Viajes', viaje);
  expect(campos.EstadoSistema).toBe('Abierto');
  expect(campos.MensajeSistema).toMatch(/^La foto de la planilla no es válida/);
  await c.enviarARevision(viaje);
  await api.sincronizar();
  expect((await api.elemento('Viajes', viaje)).campos.EstadoSistema).toBe('EnRevision');
  expect((await (await admin.get('/api/sharepoint/estado')).json()).ultimoError ?? null).toBeNull();
  await admin.cerrar();
});

test('descargas: Content-Type real, nosniff, inline y nombres hostiles codificados', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  const peaje = await api.archivo('peaje_01.jpg');
  const nombres = ['../../../tmp/x.jpg', 'a"\r\nSet-Cookie: e2e=1\r\n\r\n<script>.jpg', 'n'.repeat(400) + '.jpg', '‮gpj.exe', 'ñandú 🚛.jpg'];
  // Cada foto difiere en el largo: si no, la misma SHA-256 comparte archivo.
  for (const [i, n] of nombres.entries()) await subir(c, viaje, n, Buffer.concat([peaje, Buffer.alloc(i + 1)]));
  await subir(c, viaje, 'doc.pdf', pdfConJavaScript());
  await subir(c, viaje, 'pagina.html', jpegConHtml());
  await subir(c, viaje, 'cortada.jpg', peaje.subarray(0, peaje.length / 2));
  await c.enviarARevision(viaje);
  await api.sincronizar();
  const { viajeId, soportes } = await soportesDe(admin, 'EEA101');
  expect(soportes).toHaveLength(nombres.length + 3);

  const revisar = async (url: string, tipo: string, disposicion = /^inline; filename\*=UTF-8''[\w.%!~*'()-]+$/) => {
    const r = await admin.get(url);
    const h = r.headers();
    expect(r.status(), url).toBe(200);
    expect(h['content-type'], url).toBe(tipo);
    expect(h['x-content-type-options'], url).toBe('nosniff');
    expect(h['content-disposition'], url).toMatch(disposicion);
    expect(h['content-security-policy'], url).toContain("default-src 'none'");
    expect(h['cache-control'], url).toContain('no-store');
    expect(h['set-cookie'] ?? '', url).not.toContain('e2e=1');
    return r;
  };
  for (const a of soportes.flatMap((s) => s.archivos)) await revisar(a.url, a.nombreArchivo === 'doc.pdf' ? 'application/pdf' : 'image/jpeg');
  const fotos = (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).fotosPlanilla as { url: string }[];
  expect(fotos).toHaveLength(1);
  for (const f of fotos) await revisar(f.url, 'image/jpeg');

  // El expediente sale aunque una foto esté cortada y otra no sea una imagen.
  await prepararViajeDeApp(admin, viajeId, 'Aceptar');
  await aprobarViaje(admin, viajeId);
  const pdf = await revisar(`/api/viajes/${viajeId}/expediente.pdf`, 'application/pdf');
  expect((await pdf.body()).toString('latin1')).not.toMatch(/\/JavaScript|\/OpenAction|alert/);
  await revisar(`/api/viajes/${viajeId}/expediente.json`, 'application/json');
  // Un id de archivo de otro soporte no sirve.
  expect((await admin.get(`/api/soportes/${soportes[0]!.id}/archivos/${soportes[1]!.archivos[0]!.url.split('/').pop()}`)).status()).toBe(404);
  await admin.cerrar();
});

test('consolidado de Excel: se descarga como adjunto y los textos no son fórmulas', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  await c.enviarARevision(viaje);
  await api.sincronizar();
  const { viajeId } = await soportesDe(admin, 'EEA101');
  const guardar = await admin.enviar('POST', '/api/Planillas', {
    viajeId, origen: '=1+1', destino: '@SUM(1)', manifiesto: '=HYPERLINK("http://x.invalid")', empresaTransportadora: 'a\u0001b', fechaInicial: '2026-11-01', fechaFinal: '2026-11-05',
    flete: 1_000_000, anticipo: 0, placa: 'EEA101', gastos: [{ concepto: 'PEAJES', valor: 1_000, etiqueta: null, descripcion: null }],
  });
  expect(guardar.status(), await guardar.text()).toBe(201);
  const r = await admin.get('/api/Planillas/descargar-consolidado?desde=2026-10-01&hasta=2026-12-31');
  expect(r.status()).toBe(200);
  expect(r.headers()['content-type']).toBe('application/vnd.openxmlformats-officedocument.spreadsheetml.sheet');
  expect(r.headers()['content-disposition']).toMatch(/^attachment; filename=/);
  expect(r.headers()['x-content-type-options']).toBe('nosniff');
  const libro = await r.body();
  expect(leerDeZip(libro, 'xl/worksheets/sheet1.xml')).not.toMatch(/<(?:\w+:)?f[ >]|hyperlink/i);
  const textos = leerDeZip(libro, 'xl/sharedStrings.xml');
  expect(textos).toContain('=1+1');
  expect(textos, 'caracteres que el XML no admite').not.toMatch(/[\u0000-\u0008\u000b\u000c\u000e-\u001f]/);
  await admin.cerrar();
});

// ------------------------------------------------------------------ hallazgos

test('H29 · la planilla que no es una imagen o un PDF sano se rechaza antes de mandarla a Azure', { tag: '@api' }, async ({ api, usuario }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const planilla = await api.archivo('planilla_01.jpg');
  const estados: Record<string, number> = {};
  for (const [nombre, archivo] of [
    ['PDF con JavaScript', { ...jpg(pdfConJavaScript(), 'x.pdf'), mimeType: 'application/pdf' }],
    ['JPEG truncado', jpg(planilla.subarray(0, planilla.length / 2))],
    ['HTML con firma de JPEG', jpg(jpegConHtml())],
    ['tres bytes', jpg(Buffer.from([0xff, 0xd8, 0xff]))],
  ] as const) estados[nombre] = (await extraer(admin, archivo)).status();
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H29: solo se miran los primeros bytes: PDF con JavaScript, JPEG cortado y HTML con firma de JPEG llegan a Azure (y por H11 responden 502).');
  expect(estados).toEqual({ 'PDF con JavaScript': 415, 'JPEG truncado': 415, 'HTML con firma de JPEG': 415, 'tres bytes': 415 });
});

test('H30 · una planilla de más de 10 MB responde 413 y dice el tamaño máximo', { tag: '@api' }, async ({ api, usuario }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  // Apenas por encima del límite (10 MB + 64 KB de cuerpo). Con 20 MB, el servidor respondía y cerraba la conexión con
  // 10 MB sin leer, y a veces el cliente quedaba colgado hasta el timeout. Con un sobrante pequeño no hay esa carrera.
  const r = await extraer(admin, jpg(jpegDe(10.125)));
  const [estado, texto] = [r.status(), await r.text()];
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H30: responde 400 "Uno o más campos no tienen el formato esperado".');
  expect(estado, texto).toBe(413);
  expect(texto).toMatch(/grande|10 MB|tamaño/);
});

test('H31 · una imagen de pocos KB y millones de pixeles no dispara la memoria del backend', { tag: '@api' }, async ({ api }) => {
  // Memoria desde cero; el reinicio borra el falso de SharePoint, así que se vuelve a sembrar (cuentas nuevas).
  reiniciarBackend();
  const c = new Conductor(api, (await api.reiniciar('minima')).conductores[0]!);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  await api.sincronizar();
  const pid = readFileSync(join(ESTADO, 'backend.pid'), 'utf8').trim();
  const memoriaMb = () => Math.round(Number(execFileSync('ps', ['-o', 'rss=', '-p', pid], { encoding: 'utf8' })) / 1024);
  const bomba = pngEnorme(12_000);
  expect(bomba.length).toBeLessThan(50_000);
  const soporte = await subir(c, viaje, 'bomba.png', bomba);
  const antes = memoriaMb();
  let maxima = antes;
  const reloj = setInterval(() => { maxima = Math.max(maxima, memoriaMb()); }, 50);
  await api.sincronizar().finally(() => clearInterval(reloj));
  test.info().annotations.push({ type: 'memoria', description: `de ${antes} MB a ${maxima} MB` });
  expect(maxima - antes, `de ${antes} MB a ${maxima} MB`).toBeLessThan(100);
  const campos = (await api.elemento('Soportes', soporte)).campos;
  expect(campos.EstadoSistema).toBe('Rechazado');
  expect(campos.MotivoRechazo).toMatch(/demasiado grande/);
});

/** Justo por debajo de su tope: 40 MP el PNG y el JPEG progresivo; 120 MP el JPEG normal, que se decodifica ya reducido. */
for (const [nombre, archivo, contenido] of [
  ['PNG de 39,7 MP', 'grande.png', () => pngEnorme(6_300)],
  ['JPEG de 118 MP', 'grande.jpg', () => jpegLiso(12_000, 9_840, false)],
  ['JPEG progresivo de 39,7 MP', 'progresivo.jpg', () => jpegLiso(6_300, 6_300, true)],
] as const) {
  test(`H31 · ${nombre}: se lee sin disparar la memoria`, { tag: '@api' }, async ({ api }) => {
    reiniciarBackend();
    const c = new Conductor(api, (await api.reiniciar('minima')).conductores[0]!);
    await c.crearPerfil();
    const viaje = await c.abrirViaje({ placa: 'EEA101' });
    await api.sincronizar();
    const pid = readFileSync(join(ESTADO, 'backend.pid'), 'utf8').trim();
    const memoriaMb = () => Math.round(Number(execFileSync('ps', ['-o', 'rss=', '-p', pid], { encoding: 'utf8' })) / 1024);
    const soporte = await subir(c, viaje, archivo, contenido());
    const antes = memoriaMb();
    let maxima = antes;
    const reloj = setInterval(() => { maxima = Math.max(maxima, memoriaMb()); }, 50);
    await api.sincronizar().finally(() => clearInterval(reloj));
    test.info().annotations.push({ type: 'memoria', description: `de ${antes} MB a ${maxima} MB` });
    expect((await api.elemento('Soportes', soporte)).campos.EstadoSistema).toBe('Leido');
    // Medido: hasta 580 MB más (el progresivo). Un progresivo de 118 MP subía 1.000.
    expect(maxima - antes, `de ${antes} MB a ${maxima} MB`).toBeLessThan(800);
  });
}

test('H31 · un JPEG progresivo de 118 MP se rechaza', { tag: '@api' }, async ({ api, conductor }) => {
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  const soporte = await subir(c, viaje, 'progresivo.jpg', jpegLiso(12_000, 9_840, true));
  await api.sincronizar();
  const { campos } = await api.elemento('Soportes', soporte);
  expect(campos.EstadoSistema).toBe('Rechazado');
  expect(campos.MotivoRechazo).toMatch(/demasiado grande/);
});

test('H31 · la planilla enorme subida desde el panel responde 422 con un mensaje claro', { tag: '@api' }, async ({ api, usuario }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const r = await extraer(admin, { name: 'planilla.png', mimeType: 'image/png', buffer: pngEnorme(12_000) });
  const [estado, texto] = [r.status(), await r.text()];
  await admin.cerrar();
  expect(estado, texto).toBe(422);
  expect(texto).toContain('La imagen es demasiado grande');
});

test('H32 · si una de las fotos del soporte no es válida, el conductor se entera', { tag: '@api' }, async ({ api, conductor }) => {
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  const id = await api.crear('Soportes', c.oid, { ViajeLookupId: viaje, Tipo: 'ReciboPOS', ValorConductor: 18_700, Categoria: 'PEAJES' });
  await api.adjuntar('Soportes', id, { nombre: 'a.jpg', archivo: 'peaje_01.jpg' });
  await api.adjuntar('Soportes', id, { nombre: 'b.jpg', base64: jpegDe(16).toString('base64') });
  await c.marcarListo(id);
  await api.sincronizar();
  test.fail(marcarHallazgo, 'H32: con una foto buena y otra inválida (o de más de 15 MB), la inválida se descarta sin aviso, marca ni auditoría.');
  expect((await api.elemento('Soportes', id)).campos.MotivoRechazo).toBeTruthy();
});

test('H33 · una foto que no se puede abrir o un PDF con JavaScript se rechaza o queda marcado', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  const peaje = await api.archivo('peaje_01.jpg');
  for (const [n, b] of [['js.pdf', pdfConJavaScript()], ['cortada.jpg', peaje.subarray(0, peaje.length / 2)], ['html.jpg', jpegConHtml()]] as const) await subir(c, viaje, n, b);
  await api.sincronizar();
  const { soportes } = await soportesDe(admin, 'EEA101');
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H33: entran como Leido "sin lectura", sin alerta ni marca; el PDF con JavaScript se guarda y se sirve tal cual.');
  expect(soportes.filter((s) => s.marcas.length === 0).map((s) => `${s.archivos[0]!.nombreArchivo} ${s.estado} sin marca`)).toEqual([]);
});

test('H34 · el archivo se sirve con la extensión de su tipo real', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  await subir(c, await c.abrirViaje({ placa: 'EEA101' }), 'factura.html', jpegConHtml());
  await api.sincronizar();
  const { soportes } = await soportesDe(admin, 'EEA101');
  const disposicion = (await admin.get(soportes[0]!.archivos[0]!.url)).headers()['content-disposition'];
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H34: el nombre lo pone quien lo sube: "Guardar como" deja un .html con script (o un .exe) en el equipo del revisor.');
  expect(disposicion).toMatch(/\.jpg$/);
});
