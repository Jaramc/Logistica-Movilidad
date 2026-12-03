import { test, expect } from '../../soporte/fixtures';
import { aprobarViaje, prepararViajeDeApp, sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { ApiPanel, abrirDetalleViaje, irA, pestana } from '../../soporte/panel';

/**
 * Bloque 5: permisos que dependen de los datos e IDOR. Lo que la interfaz oculta también lo rechaza
 * la API, y un id de un viaje, soporte o conductor no sirve a través de otro.
 */

// Cada prueba abre viajes con los mismos conductores y placas: base nueva en cada una.
test.use({ semillaPorPrueba: true });

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

test.describe('lo que la interfaz oculta, la API lo rechaza', () => {
  test.describe('revisor', () => {
    test.use({ rol: 'revisor' });

    test('no puede aceptar una alerta roja ni aprobar en rojo', async ({ page, api, usuario, guardias, conductor }) => {
      const admin = await sesionApi(guardias, usuario('administrador'), api);
      const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
      const panel = new ApiPanel(page, guardias);
      const alertas = async () => (await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas as { id: number; codigo: string; nivel: string; estado: string; version: number; detalle: string }[];
      const roja = (await alertas()).find((a) => a.nivel === 'Roja' && a.estado === 'Abierta')!;

      await page.goto('/');
      await abrirDetalleViaje(page, 'EEA101');
      await pestana(page, 'Alertas');
      const tarjeta = page.getByRole('listitem', { name: `Alerta ${roja.codigo}` }).filter({ hasText: roja.detalle });
      await expect(tarjeta.getByRole('button', { name: 'Rechazar' })).toBeVisible();
      await expect(tarjeta.getByRole('button', { name: 'Aceptar' })).toHaveCount(0);
      const r = await panel.enviar('POST', `/api/viajes/${viajeId}/alertas/${roja.id}/decidir`, { decision: 'Aceptar', comentario: 'yo puedo', version: roja.version });
      expect(r.status()).toBe(403);
      expect((await alertas()).find((a) => a.id === roja.id)!.estado).toBe('Abierta');

      // Todo decidido y en rojo: el Revisor ve por qué no puede, y la API también se lo niega.
      const revisor = await sesionApi(guardias, usuario('revisor', 1), api);
      await prepararViajeDeApp(revisor, viajeId, 'Rechazar');
      await page.reload();
      await abrirDetalleViaje(page, 'EEA101');
      await expect(page.getByText('El viaje está en rojo: solo un Administrador puede aprobarlo.')).toBeVisible();
      await expect(page.getByRole('button', { name: 'Aprobar viaje' })).toBeDisabled();
      for (const cuerpo of [{}, { justificacion: 'yo puedo' }]) {
        expect((await panel.enviar('POST', `/api/viajes/${viajeId}/aprobar`, cuerpo)).status()).toBe(403);
      }
      expect((await panel.json(`/api/viajes/${viajeId}`)).estado).toBe('EnRevision');
    });

    test('H13 · no ve "Registrar pago o descuento": la API solo se lo permite al Administrador', async ({ page, api, usuario, guardias, conductor }) => {
      const admin = await sesionApi(guardias, usuario('administrador'), api);
      const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
      await prepararViajeDeApp(admin, viajeId, 'Aceptar');
      await aprobarViaje(admin, viajeId);
      await page.goto('/');
      await abrirDetalleViaje(page, 'EEA101');
      await expect(page.getByText('Aprobado', { exact: true })).toBeVisible();
      test.fail(marcarHallazgo, 'H13: el Revisor ve el botón y recibe 403 al guardar.');
      await expect(page.getByRole('button', { name: 'Registrar pago o descuento' })).toHaveCount(0, { timeout: 2_000 });
    });
  });

  test.describe('consulta', () => {
    test.use({ rol: 'consulta' });

    test('ve el viaje sin ninguna acción, y la API rechaza las que intente', async ({ page, api, usuario, guardias, conductor }) => {
      const admin = await sesionApi(guardias, usuario('administrador'), api);
      const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
      const panel = new ApiPanel(page, guardias);
      await page.goto('/');
      await abrirDetalleViaje(page, 'EEA101');
      const ninguno = async (nombres: RegExp) => expect(page.locator('main').getByRole('button', { name: nombres })).toHaveCount(0);
      await expect(page.getByRole('heading', { name: 'Traslados' })).toBeVisible();
      await ninguno(/Registrar|Aprobar|Revisar planilla|Cargar planilla|Reabrir/);
      await pestana(page, 'Soportes');
      await expect(page.getByTestId('totales-soportes')).toBeVisible();
      await ninguno(/Aceptar|Rechazar/);
      await pestana(page, 'Conciliación');
      await expect(page.getByRole('table')).toBeVisible();
      await ninguno(/Justificar|Anular/);
      await pestana(page, 'Alertas');
      await expect(page.getByText(/alertas? abiertas? por decidir\./)).toBeVisible();
      await ninguno(/Aceptar|Rechazar/);

      const soporte = (await panel.json(`/api/viajes/${viajeId}/soportes`)).soportes[0];
      const alerta = (await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas[0];
      for (const [ruta, cuerpo] of [
        [`/api/soportes/${soporte.id}/aceptar`, { valorAceptado: null, justificacion: null, version: soporte.version }],
        [`/api/viajes/${viajeId}/alertas/${alerta.id}/decidir`, { decision: 'Rechazar', comentario: 'x', version: alerta.version }],
        [`/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio: 'Efectivo', nota: null }],
        [`/api/viajes/${viajeId}/justificaciones`, { categoria: 'PARQUEO', valor: 1_000, texto: 'x' }],
        [`/api/viajes/${viajeId}/aprobar`, {}],
      ] as const) {
        expect((await panel.enviar('POST', ruta, cuerpo)).status(), ruta).toBe(403);
      }
    });
  });

  for (const rol of ['consulta', 'revisor'] as const) {
    test.describe(`catálogos como ${rol}`, () => {
      test.use({ rol });

      test('H13 · no ve los formularios ni botones de conductores y vehículos', async ({ page }) => {
        await page.goto('/');
        const main = page.locator('main');
        await irA(page, 'Conductores');
        await expect(main.getByRole('row').filter({ hasText: 'CONDUCTOR UNO E2E' })).toBeVisible();
        const conductores = await main.getByRole('button', { name: /Crear conductor|Editar|Saldo inicial|Desactivar/ }).count();
        await irA(page, 'Vehículos');
        await expect(main.getByRole('row').filter({ hasText: 'EEA101' })).toBeVisible();
        const vehiculos = await main.getByRole('button', { name: /Crear vehículo|Desactivar/ }).count();
        test.fail(marcarHallazgo, 'H13: la interfaz muestra acciones que el rol no puede hacer.');
        expect({ conductores, vehiculos }).toEqual({ conductores: 0, vehiculos: 0 });
      });
    });
  }
});

test('IDOR: un id de otro viaje, soporte o conductor no sirve a través de este', { tag: '@api' }, async ({ api, usuario, guardias, conductor, semilla }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const a = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  const b = await viajeDeApp(conductor(2), api, admin, { placa: 'EEA102', conPlanilla: true });
  const json = async (ruta: string) => (await admin.get(ruta)).json();
  const estado = async (ruta: string) => (await admin.get(ruta)).status();
  const [sa, sb] = [await json(`/api/viajes/${a.viajeId}/soportes`), await json(`/api/viajes/${b.viajeId}/soportes`)];

  await test.step('archivo de un soporte con el id de otro; foto de la planilla de otro viaje', async () => {
    const [soporteA, soporteB] = [sa.soportes[0], sb.soportes[0]];
    expect(await estado(`/api/soportes/${soporteB.id}/archivos/${soporteB.archivos[0].id}`)).toBe(200);
    expect(await estado(`/api/soportes/${soporteA.id}/archivos/${soporteB.archivos[0].id}`)).toBe(404);
    expect(await estado(`/api/viajes/${b.viajeId}/archivos/${sb.fotosPlanilla[0].id}`)).toBe(200);
    expect(await estado(`/api/viajes/${a.viajeId}/archivos/${sb.fotosPlanilla[0].id}`)).toBe(404);
    expect(await estado(`/api/soportes/${soporteA.id}/archivos/${sa.fotosPlanilla[0].id}`)).toBe(404);
  });

  await test.step('alerta de un viaje decidida a través de otro', async () => {
    const alerta = (await json(`/api/viajes/${b.viajeId}/alertas`)).alertas.find((x: { estado: string }) => x.estado === 'Abierta');
    const r = await admin.enviar('POST', `/api/viajes/${a.viajeId}/alertas/${alerta.id}/decidir`, { decision: 'Aceptar', comentario: 'x', version: alerta.version });
    expect(r.status()).toBe(404);
    expect((await json(`/api/viajes/${b.viajeId}/alertas`)).alertas.find((x: { id: number }) => x.id === alerta.id).estado).toBe('Abierta');
  });

  await test.step('justificación anulada desde otro viaje', async () => {
    const creada = await admin.enviar('POST', `/api/viajes/${b.viajeId}/justificaciones`, { categoria: 'PARQUEO', valor: 10_000, texto: 'Prueba' });
    expect(creada.status(), await creada.text()).toBeLessThan(300);
    const j = (await json(`/api/viajes/${b.viajeId}/conciliacion`)).justificaciones[0];
    expect((await admin.enviar('POST', `/api/viajes/${a.viajeId}/justificaciones/${j.id}/anular`, { motivo: 'x' })).status()).toBe(404);
    expect((await json(`/api/viajes/${b.viajeId}/conciliacion`)).justificaciones[0].vigente).toBe(true);
  });

  await test.step('pago con el viaje de otro conductor', async () => {
    const id = semilla.conductores[0]!.id;
    const r = await admin.enviar('POST', `/api/conductores/${id}/pagos`, { viajeId: b.viajeId, tipo: 'PagoEmpresa', valor: 1_000, fecha: '2026-11-03' });
    expect(r.status()).toBe(422);
    expect((await json(`/api/conductores/${id}`)).saldo).toBe(0);
    expect((await json(`/api/conductores/${id}/movimientos`)).totalCount).toBe(0);
  });

  await test.step('expediente con ?numero= inexistente o de otro viaje', async () => {
    for (const viaje of [a, b]) {
      await prepararViajeDeApp(admin, viaje.viajeId, 'Aceptar');
      await aprobarViaje(admin, viaje.viajeId);
    }
    // B se reabre y se vuelve a aprobar: tiene el expediente 2; A solo el 1.
    expect((await admin.enviar('POST', `/api/viajes/${b.viajeId}/reabrir`, { motivo: 'Prueba' })).status()).toBe(200);
    await aprobarViaje(admin, b.viajeId);
    expect(await estado(`/api/viajes/${b.viajeId}/expediente.json?numero=2`)).toBe(200);
    for (const tipo of ['expediente.json', 'expediente.pdf', 'expediente/verificar']) {
      expect(await estado(`/api/viajes/${a.viajeId}/${tipo}?numero=1`), tipo).toBe(200);
      for (const numero of ['2', '999', '0', '-1']) expect(await estado(`/api/viajes/${a.viajeId}/${tipo}?numero=${numero}`), `${tipo} ${numero}`).toBe(404);
      for (const numero of ['2147483648', 'abc', '1.5']) expect(await estado(`/api/viajes/${a.viajeId}/${tipo}?numero=${numero}`), `${tipo} ${numero}`).toBe(400);
    }
    const textoA = await (await admin.get(`/api/viajes/${a.viajeId}/expediente.json`)).text();
    expect(textoA).toContain('EEA101');
    expect(textoA).not.toContain('EEA102');
  });
});

/** El único endpoint que hoy no da 404 con un conductor que no existe (H14). */
const MOVIMIENTOS = '/api/conductores/{id}/movimientos';

test('ids negativos, cero, enormes y no numéricos: siempre 4xx, nunca 2xx ni 5xx', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const raros = ['-1', '0', '2147483647', '2147483648', '99999999999999999999', 'abc', '1.5', '1e3', '%20', '%00', '..%2f..%2fetc', "1'%20OR%20'1'='1"];
  const problemas: string[] = [];
  let llamadas = 0;
  for (const [plantilla, ops] of Object.entries((await api.openapi()).paths)) {
    const parametros = plantilla.match(/\{\w+\}/g) ?? [];
    for (const [parametro, raro] of parametros.flatMap((p) => raros.map((r) => [p, r] as const))) {
      const ruta = plantilla.replace(parametro, raro).replace(/\{\w+\}/g, '999999');
      for (const m of Object.keys(ops)) {
        if (plantilla === MOVIMIENTOS && /^-?\d{1,10}$/.test(raro) && raro !== '2147483648') continue; // H14
        const r = m === 'get' ? await admin.get(ruta) : await admin.enviar(m.toUpperCase(), ruta, {});
        llamadas++;
        const texto = await r.text();
        if (r.status() < 400 || r.status() >= 500) problemas.push(`${m.toUpperCase()} ${ruta} → ${r.status()}`);
        if (/ at [\w.]+\(|Npgsql|SELECT |Exception/.test(texto)) problemas.push(`${m.toUpperCase()} ${ruta}: detalles internos en la respuesta`);
      }
    }
  }
  expect(llamadas).toBeGreaterThan(300);
  expect(problemas).toEqual([]);
});

test('H14 · los movimientos de un conductor que no existe responden 404', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  expect((await admin.get('/api/conductores/999999')).status()).toBe(404);
  test.fail(marcarHallazgo, 'H14: responde 200 con una lista vacía.');
  expect((await admin.get('/api/conductores/999999/movimientos')).status()).toBe(404);
});
