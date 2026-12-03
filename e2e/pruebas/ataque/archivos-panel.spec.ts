import { ejecutable, html, jpegConHtml, jpegDe, pdfConJavaScript, svg, type ArchivoAtaque } from '../../soporte/archivos';
import { sesionApi } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { abrirDetalleViaje, pestana } from '../../soporte/panel';

/** Bloque 7, con navegador: subir la planilla desde el panel y abrir los archivos que mandó un conductor. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

test('subir la planilla: cada archivo no válido muestra un mensaje claro y deja subir otro', async ({ page, api, conductor }) => {
  const c = conductor(1);
  await c.crearPerfil();
  await c.abrirViaje({ placa: 'EEA101' });
  await api.sincronizar();
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await page.getByRole('button', { name: 'Cargar planilla' }).click();
  const archivo = (name: string, mimeType: string, buffer: Buffer): ArchivoAtaque => ({ name, mimeType, buffer });
  const campo = page.locator('input[type="file"]').first();
  for (const [a, mensaje] of [
    [archivo('virus.jpg', 'image/jpeg', ejecutable()), 'El contenido binario no coincide'],
    [archivo('x.svg', 'image/svg+xml', svg()), 'El contenido binario no coincide'],
    [archivo('x.html', 'text/html', html()), 'El contenido binario no coincide'],
    [archivo('vacio.jpg', 'image/jpeg', Buffer.alloc(0)), 'está vacío'],
    [archivo('grande.jpg', 'image/jpeg', jpegDe(20)), 'tamaño máximo permitido de 10 MB'],
  ] as const) {
    await campo.setInputFiles(a);
    await expect(page.getByRole('alert').filter({ hasText: mensaje }), a.name).toBeVisible();
  }
  await campo.setInputFiles(archivo('planilla.jpg', 'image/jpeg', await api.archivo('planilla_01.jpg')));
  await expect(page.getByAltText('Comprobante físico de la planilla cargado')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Renglones de Gastos/ })).toBeVisible();
});

test('abrir los archivos de un conductor en el navegador no ejecuta nada', async ({ page, api, usuario, guardias, conductor, browser, storageState }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  for (const [nombreArchivo, contenido] of [
    ['pagina.html', jpegConHtml()], ['js.pdf', pdfConJavaScript()],
  ] as const) await c.subirSoporte({ viaje, tipo: 'ReciboPOS', valor: 1_000, categoria: 'OTROS', nombreArchivo, base64: contenido.toString('base64') });
  await api.sincronizar();

  // En la pestaña Soportes: la imagen falsa queda rota y nada corre (guardias).
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await pestana(page, 'Soportes');
  await expect(page.getByAltText('Foto pagina.html')).toBeAttached();
  await expect(page.getByLabel('Archivo js.pdf')).toBeVisible();

  // Abiertos directamente. En un contexto aparte: el visor de imágenes de Chromium deja errores de CSP
  // en la consola por sus propios estilos, que los guardias contarían.
  const contexto = await browser.newContext({ ignoreHTTPSErrors: true, baseURL: new URL(page.url()).origin, storageState });
  const dialogos: string[] = [];
  contexto.on('dialog', (d) => { dialogos.push(d.message()); void d.dismiss(); });
  const viajeId = (await (await admin.get('/api/viajes?placa=EEA101')).json()).items[0].id as number;
  const soportes = (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes as { archivos: { url: string; nombreArchivo: string }[] }[];
  expect(soportes).toHaveLength(2);
  for (const { url, nombreArchivo } of soportes.flatMap((s) => s.archivos)) {
    const pestanaNueva = await contexto.newPage();
    const descarga = pestanaNueva.waitForEvent('download', { timeout: 3_000 }).catch(() => null);
    const abierta = await pestanaNueva.goto(url).then(() => true, () => false); // Chromium sin ventana descarga los PDF
    if (abierta) {
      await pestanaNueva.waitForTimeout(500);
      expect(await pestanaNueva.locator('script').count(), nombreArchivo).toBe(0);
    } else {
      expect(await descarga, `${nombreArchivo}: ni se abrió ni se descargó`).not.toBeNull();
    }
    await pestanaNueva.close();
  }
  await contexto.close();
  await admin.cerrar();
  expect(dialogos).toEqual([]);
});
