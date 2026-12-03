import { test, expect } from '../../soporte/fixtures';
import { sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { ApiPanel, irA } from '../../soporte/panel';

/**
 * Bloque 5: conductor contra conductor, por el falso de SharePoint. En el tenant, las listas solo
 * dejan editar los elementos propios (WriteSecurity = 2), pero eso no está verificado y el backend
 * debe defenderse solo: lo que un conductor haga sobre elementos ajenos se rechaza, se audita y no
 * cruza datos.
 */

// Cada prueba abre viajes con los mismos conductores y placas: base nueva en cada una.
test.use({ semillaPorPrueba: true });

test('un conductor no puede subir un soporte al viaje de otro', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const ajeno = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const intruso = conductor(2);
  await intruso.crearPerfil();

  const soporte = await intruso.subirSoporte({ viaje: ajeno.viajeItem, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
  await api.sincronizar();

  expect((await api.elemento('Soportes', soporte)).campos.MotivoRechazo).toBe('Este viaje no es tuyo.');
  const soportes = (await (await admin.get(`/api/viajes/${ajeno.viajeId}/soportes`)).json()).soportes as unknown[];
  expect(soportes).toHaveLength(1); // solo la factura del dueño
  const auditoria = await (await admin.get('/api/auditoria?pagina=1&tamano=50&accion=SoporteSospechoso')).json();
  expect(auditoria.totalCount).toBe(1);
});

test('H12 · un conductor no puede mandar a revisión el viaje de otro', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  // H12 (corregido en el PR #24): el viaje ajeno quedaba EnRevision con una planilla leída de la foto del intruso.
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const ajeno = await viajeDeApp(conductor(3), api, admin, { placa: 'EEA103' });
  const intruso = conductor(2);
  await intruso.crearPerfil();

  await api.adjuntar('Viajes', ajeno.viajeItem, { nombre: 'planilla_01.jpg', archivo: 'planilla_01.jpg', autor: intruso.oid });
  await intruso.editar('Viajes', ajeno.viajeItem, { EstadoApp: 'EnviadoARevision' });
  await api.sincronizar();

  const viaje = await (await admin.get(`/api/viajes/${ajeno.viajeId}`)).json();
  expect(viaje.estado).toBe('Abierto');
  expect(viaje.planillaId).toBeNull();
  const auditoria = await (await admin.get('/api/auditoria?pagina=1&tamano=50&accion=EdicionAjenaSharePoint')).json();
  expect(auditoria.totalCount).toBe(2); // el adjunto y el cambio de estado
  expect((await api.elemento('Viajes', ajeno.viajeItem)).campos.MensajeSistema)
    .toBe('Este elemento tiene un cambio que no hiciste. La administración lo está revisando.');
});

test.describe('elementos detenidos en el panel', () => {
  test.use({ rol: 'administrador' });

  test('el Administrador ve el elemento detenido, abre su auditoría y lo libera con comentario', async ({ page, api, guardias, conductor }) => {
    const panel = new ApiPanel(page, guardias);
    const dueno = conductor(1);
    const intruso = conductor(2);
    await dueno.crearPerfil();
    const item = await dueno.abrirViaje({ placa: 'EEA101' });
    await api.sincronizar();
    await api.adjuntar('Viajes', item, { nombre: 'planilla_01.jpg', archivo: 'planilla_01.jpg', autor: intruso.oid });
    await intruso.editar('Viajes', item, { EstadoApp: 'EnviadoARevision' });
    await api.sincronizar();

    await page.goto('/');
    await irA(page, 'Elementos detenidos');
    const filaDetenido = page.getByTestId(`detenido-Viajes-${item}`);
    await expect(filaDetenido).toContainText(dueno.datos.nombre);
    await expect(filaDetenido).toContainText(intruso.datos.nombre);
    await filaDetenido.getByRole('button', { name: 'Ver auditoría' }).click();
    await expect(page.getByRole('row').filter({ hasText: 'EdicionAjenaSharePoint' })).toHaveCount(2);

    await irA(page, 'Elementos detenidos');
    await filaDetenido.getByRole('button', { name: 'Liberar' }).click();
    await page.getByLabel('Comentario').fill('Hablado con el dueño');
    await page.getByRole('button', { name: 'Confirmar liberación' }).click();
    await expect(page.getByText('No hay elementos detenidos.')).toBeVisible();

    await api.sincronizar();
    const viajes = await panel.json('/api/viajes?pagina=1&tamano=20&placa=EEA101');
    expect(viajes.items[0].estado).toBe('EnRevision');
  });
});

test('H12 · editar el soporte de otro conductor queda auditado como edición ajena', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  // H12 (corregido en el PR #24): la auditoría no decía que lo editó otra persona ni lo marcaba como sospechoso.
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const ajeno = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const intruso = conductor(2);
  await intruso.crearPerfil();

  await intruso.editar('Soportes', ajeno.soporteItem, { ValorConductor: 999_999 });
  await api.sincronizar();

  const soporte = (await (await admin.get(`/api/viajes/${ajeno.viajeId}/soportes`)).json()).soportes[0];
  expect(soporte.valorConductor).toBe(120_000);
  const ajena = await (await admin.get('/api/auditoria?pagina=1&tamano=50&accion=EdicionAjenaSharePoint')).json();
  expect(ajena.totalCount).toBe(1);
  const sospechoso = await (await admin.get('/api/auditoria?pagina=1&tamano=50&accion=SoporteSospechoso')).json();
  expect(sospechoso.totalCount).toBe(1);
});

test('inventar un IdSistema no cruza datos entre conductores', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const ajeno = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const intruso = conductor(2);
  await intruso.crearPerfil();

  // El intruso abre su propio viaje diciendo que es el del otro (IdSistema es un campo del backend).
  const propio = await intruso.abrirViaje({ placa: 'EEA102', extra: { IdSistema: ajeno.viajeId } });
  await api.sincronizar();

  const publicado = await api.elemento('Viajes', propio);
  expect(publicado.campos.IdSistema).not.toBe(ajeno.viajeId);
  const viajeAjeno = await (await admin.get(`/api/viajes/${ajeno.viajeId}`)).json();
  expect(viajeAjeno.conductorNombre).toBe(conductor(1).datos.nombre);
  expect(viajeAjeno.placa).toBe('EEA101');
  // El elemento del dueño no cambió.
  expect((await api.elemento('Viajes', ajeno.viajeItem)).campos.IdSistema).toBe(ajeno.viajeId);
});
