import { randomUUID } from 'node:crypto';
import { test, expect } from '../../soporte/fixtures';
import { Conductor } from '../../soporte/conductor';
import { ApiPanel, abrirDetalleViaje, fila, irA, llenarMonto, pestana } from '../../soporte/panel';
import { URL_FRONTEND } from '../../soporte/entorno';
import { iniciarSesionPorInterfaz } from '../../soporte/sesion';

/**
 * Bloque 3: el flujo feliz de la administración, de punta a punta y por la interfaz. Un
 * Administrador y un Revisor, desde iniciar sesión hasta que el viaje queda Saldado. Cada paso
 * comprueba lo que se ve en pantalla y lo que quedó en la API. Datos ficticios.
 *
 * Paso 12 (decidido, ver docs/e2e-hallazgos.md): el viaje cierra a favor del conductor; la FIFO le
 * descuenta primero el saldo inicial (−63.500); un PagoEmpresa parcial y otro por el resto lo dejan
 * Saldado; aparte un DescuentoNomina no lo cambia.
 */

const CONDUCTORA = 'CONDUCTORA FELIZ E2E';
const CEDULA = '1000000099';
const CUENTA = 'feliz@e2e.test';
const PLACA = 'FEL123';
const FLETE = 3_000_000;

const pesos = (v: number) => new RegExp(`\\$\\s?${Math.abs(v).toLocaleString('es-CO').replace(/\./g, '\\.')}`);

test('flujo completo de la administración: del inicio de sesión al viaje saldado', async ({ page, api, usuario, abrirSesion, guardias }) => {
  test.setTimeout(240_000);
  const admin = usuario('administrador');
  const panel = new ApiPanel(page, guardias);
  const oid = randomUUID();
  let conductorId = 0;
  let viajeId = 0;
  let viajeItem = 0;
  let conductora: Conductor;

  await test.step('1. Iniciar sesión con 2FA', async () => {
    await iniciarSesionPorInterfaz(page, admin, api);
    const me = await panel.json('/api/auth/me');
    expect(me.roles).toContain('Administrador');
  });

  await test.step('2. Crear la conductora, su saldo inicial (−63.500), vincular su cuenta y crear el vehículo', async () => {
    await irA(page, 'Conductores');
    await page.getByLabel('Nombre completo').fill(CONDUCTORA);
    await page.getByLabel('Cédula').fill(CEDULA);
    await page.getByRole('button', { name: 'Crear conductor' }).click();
    const filaConductora = fila(page, CONDUCTORA);
    await expect(filaConductora).toBeVisible();

    const lista = await panel.json<{ id: number; nombreCompleto: string }[]>('/api/conductores');
    conductorId = lista.find((c) => c.nombreCompleto === CONDUCTORA)!.id;

    await filaConductora.getByRole('button', { name: 'Saldo inicial' }).click();
    const dialogo = page.getByTestId('dialogo-saldo-inicial');
    await llenarMonto(dialogo.getByLabel('Valor'), 63_500);
    await dialogo.getByTestId('direccion-saldo-inicial').selectOption('ConductorDebe');
    await dialogo.getByLabel('Justificación').fill('Saldo de la planilla anterior (ficticio)');
    await dialogo.getByRole('button', { name: 'Guardar saldo inicial' }).click();
    await expect(dialogo).toBeHidden();
    expect((await panel.json(`/api/conductores/${conductorId}`)).saldo).toBe(-63_500);

    await filaConductora.getByRole('button', { name: 'Cuenta 365' }).click();
    const cuenta = page.getByRole('form', { name: 'Cuenta de Microsoft 365' });
    await cuenta.getByLabel('Id de objeto (Entra ID)').fill(oid);
    await cuenta.getByLabel('Cuenta (UPN)').fill(CUENTA);
    await cuenta.getByRole('button', { name: 'Vincular cuenta' }).click();
    await expect(filaConductora).toContainText(CUENTA);
    const datos = await panel.json(`/api/conductores/${conductorId}`);
    expect(datos.cuentaVinculada).toBe(true);

    await irA(page, 'Vehículos');
    await page.getByLabel('Placa').fill(PLACA.toLowerCase()); // la interfaz la pasa a mayúsculas
    await page.getByRole('button', { name: 'Crear vehículo' }).click();
    await expect(fila(page, PLACA)).toBeVisible();

    conductora = new Conductor(api, {
      id: conductorId, codigo: datos.codigo, nombre: CONDUCTORA, cedula: CEDULA, entraObjectId: oid, cuentaMicrosoft: CUENTA,
    });
  });

  await test.step('3. La conductora abre un viaje desde la app → aparece en la bandeja con semáforo', async () => {
    await api.sincronizar(); // publica la placa nueva en el sitio
    await conductora.crearPerfil();
    viajeItem = await conductora.abrirViaje({ placa: PLACA, flete: FLETE, anticipoDeclarado: 150_000, cliente: 'CLIENTE FELIZ E2E' });
    await api.sincronizar();

    await irA(page, 'Viajes');
    const filaViaje = fila(page, PLACA);
    await expect(filaViaje).toContainText(CONDUCTORA);
    await expect(filaViaje.getByLabel(/^Semáforo: Verde/)).toBeVisible();

    const bandeja = await panel.json(`/api/viajes?pagina=1&tamano=20&placa=${PLACA}`);
    viajeId = bandeja.items[0].id;
    const viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.modoLiquidacion).toBe('Soportes');
    expect(viaje.estado).toBe('Abierto');
    expect((await api.elemento('Viajes', viajeItem)).campos.IdSistema).toBe(viajeId);
  });

  await test.step('4. Registrar dos anticipos (traslados)', async () => {
    await abrirDetalleViaje(page, PLACA);
    for (const [valor, medio] of [[100_000, 'Transferencia'], [50_000, 'Efectivo']] as const) {
      await page.getByRole('button', { name: 'Registrar traslado' }).click();
      await llenarMonto(page.getByLabel('Valor'), valor);
      await page.getByLabel('Medio').selectOption(medio);
      await page.getByRole('button', { name: 'Guardar traslado' }).click();
      await expect(fila(page, medio)).toContainText(pesos(valor));
    }
    const viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.traslados).toHaveLength(2);
    expect(viaje.anticipoTraslados).toBe(150_000);
  });

  await test.step('5. La conductora sube los soportes y corre la sincronización', async () => {
    await conductora.subirSoporte({ viaje: viajeItem, tipo: 'FacturaElectronica', valor: 120_000, categoria: 'ACPM', archivo: 'factura_qr_01.jpg' });
    await conductora.subirSoporte({ viaje: viajeItem, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
    await conductora.subirSoporte({
      viaje: viajeItem, tipo: 'ReciboInformal', valor: 30_000, categoria: 'OTROS', archivo: 'recibo_01.jpg',
      nombreVendedor: 'TALLER DE LA VIA E2E', documentoVendedor: '79000111', nota: 'Montada de llanta',
    });
    await conductora.subirSoporte({
      viaje: viajeItem, tipo: 'ReciboInformal', valor: 45_000, categoria: 'OTROS', archivo: 'desconocido_01.jpg',
      nombreVendedor: 'PARQUEADERO E2E', documentoVendedor: '79000222', nota: 'Propina',
    });
    const ciclo = await api.sincronizar();
    expect(ciclo.soportesLeidos).toBe(4);
  });

  /** Soporte del viaje por su valor (la API del panel no expone el id del elemento de SharePoint). */
  const soportePorValor = async (valor: number): Promise<{ id: number; version: number; estado: string; categoriaConductor: string | null }> => {
    const datos = await panel.json(`/api/viajes/${viajeId}/soportes`);
    return datos.soportes.find((s: { valorConductor: number }) => s.valorConductor === valor);
  };

  await test.step('6. Pestaña Soportes: aceptar dos, corregir la categoría de uno y rechazar uno con motivo', async () => {
    await page.reload(); // la interfaz no se refresca sola con lo que llega de SharePoint
    await abrirDetalleViaje(page, PLACA);
    await pestana(page, 'Soportes');
    const tabla = page.getByRole('table');

    for (const [texto, valor] of [['Factura', 120_000], ['peaje', 18_700]] as const) {
      const filaSoporte = fila(tabla, new RegExp(texto, 'i')).filter({ hasText: pesos(valor) });
      await filaSoporte.getByRole('button', { name: 'Aceptar' }).click();
      await page.getByRole('form', { name: 'Aceptar soporte' }).getByRole('button', { name: 'Confirmar aceptación' }).click();
      await expect(filaSoporte).toContainText('Aceptado');
    }

    // H01: el diálogo de aceptar no permite corregir la categoría (el backend sí). Se hace por la API,
    // como lo haría el panel; la prueba que lo demuestra está en hallazgos-flujo.spec.ts.
    const recibo = await soportePorValor(30_000);
    const r = await panel.enviar('POST', `/api/soportes/${recibo.id}/aceptar`, { valorAceptado: 30_000, justificacion: 'Recibo informal completo: se acepta el valor del conductor.', version: recibo.version, categoria: 'CARGUE' });
    expect(r.status(), await r.text()).toBe(200);

    const filaPropina = fila(tabla, pesos(45_000));
    await filaPropina.getByRole('button', { name: 'Rechazar' }).click();
    const formRechazo = page.getByRole('form', { name: 'Rechazar soporte' });
    await formRechazo.getByLabel('Motivo del rechazo (lo verá el conductor)').fill('La propina no es un gasto del viaje.');
    await formRechazo.getByRole('button', { name: 'Confirmar rechazo' }).click();
    await expect(filaPropina).toContainText('Rechazado');
    await expect(filaPropina).toContainText('La propina no es un gasto del viaje.');

    const lista = (await panel.json(`/api/viajes/${viajeId}/soportes`)).soportes as { estado: string; valorConductor: number }[];
    expect(lista.filter((s) => s.estado === 'Aceptado').map((s) => s.valorConductor).sort()).toEqual([120_000, 18_700, 30_000].sort());
    expect(lista.filter((s) => s.estado === 'Rechazado').map((s) => s.valorConductor)).toEqual([45_000]);
    const conciliacion = await panel.json(`/api/viajes/${viajeId}/conciliacion`);
    expect(JSON.stringify(conciliacion.categorias.map((c: { categoria: string }) => c.categoria))).toContain('CARGUE');
  });

  await test.step('7. La conductora envía el viaje a revisión con la planilla → "Revisar planilla", corregir un renglón y guardar', async () => {
    await conductora.enviarARevision(viajeItem, 'planilla_01.jpg');
    await api.sincronizar();
    expect((await panel.json(`/api/viajes/${viajeId}`)).estado).toBe('EnRevision');

    await page.reload();
    await abrirDetalleViaje(page, PLACA);
    await expect(page.getByText('La planilla llegó de la app y nadie la ha revisado.')).toBeVisible();
    await page.getByRole('button', { name: 'Revisar planilla' }).click();
    await expect(page.getByTestId('cabecera-viaje')).toContainText(PLACA);

    // La foto es de otra fecha (fixture): la revisora corrige las fechas al periodo del viaje. Sin
    // esto, guardar responde 422 con las fechas a corregir (H04, ver hallazgos-flujo.spec.ts).
    await page.getByRole('button', { name: 'Datos del Viaje y Contrato' }).click();
    await page.getByLabel('Fecha Inicial').fill('2026-11-01');
    await page.getByLabel('Fecha Final').fill('2026-11-05');
    await page.getByRole('button', { name: /^Renglones de Gastos/ }).click();

    const peajes = page.getByLabel('Valor del gasto PEAJES');
    await expect(peajes).toHaveValue(/32\.900/);
    await llenarMonto(peajes, 18_700);

    const revisado = page.getByTestId('advertencias-revision').getByRole('checkbox');
    if (await revisado.count()) await revisado.check();
    await page.getByRole('button', { name: 'Aprobar y Guardar en BD' }).click();
    await expect(page.getByRole('tablist', { name: 'Secciones del viaje' })).toBeVisible();

    const viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.planillaPendiente).toBe(false);
    const planilla = await panel.json(`/api/planillas/${viaje.planillaId}`);
    expect(JSON.stringify(planilla)).toContain('18700');
  });

  await test.step('8. Conciliación: justificar una diferencia sin soporte', async () => {
    await pestana(page, 'Conciliación');
    const parqueo = page.getByRole('row', { name: 'Categoría PARQUEO' });
    await parqueo.getByRole('button', { name: 'Justificar sin soporte' }).click();
    const form = page.getByRole('region', { name: 'Justificar PARQUEO' });
    await form.getByLabel('Justificación').fill('Parqueadero sin factura en la vía (ficticio)');
    await form.getByRole('button', { name: 'Guardar justificación' }).click();
    await expect(page.getByText('Justificaciones sin soporte')).toBeVisible();

    const conciliacion = await panel.json(`/api/viajes/${viajeId}/conciliacion`);
    expect(conciliacion.totalJustificado).toBe(178_000);
    expect(conciliacion.justificaciones).toHaveLength(1);
  });

  await test.step('9. Alertas: el revisor decide las amarillas; la administradora acepta una roja con comentario', async () => {
    await pestana(page, 'Alertas');
    const alertas = (await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas as { id: number; codigo: string; nivel: string; estado: string; detalle: string }[];
    const abiertas = alertas.filter((a) => a.estado === 'Abierta');
    const rojas = abiertas.filter((a) => a.nivel === 'Roja');
    expect(rojas.length, 'el escenario necesita al menos una alerta roja').toBeGreaterThan(0);

    // La administradora acepta la primera roja.
    const primera = page.getByRole('listitem', { name: `Alerta ${rojas[0]!.codigo}` }).filter({ hasText: rojas[0]!.detalle });
    await primera.getByRole('button', { name: 'Aceptar' }).click();
    await primera.getByLabel('Comentario').fill('Revisado con la conductora: el gasto es real.');
    await primera.getByRole('button', { name: 'Confirmar: aceptar' }).click();
    await expect(primera).toContainText(/Decidida por/);

    // El revisor, en su propia sesión: acepta las amarillas; las demás rojas solo puede rechazarlas.
    const revisor = await abrirSesion('revisor');
    await revisor.goto('/');
    await abrirDetalleViaje(revisor, PLACA);
    await pestana(revisor, 'Alertas');
    await expect(revisor.getByText(/alertas? abiertas? por decidir\./)).toBeVisible(); // ya cargó
    type Alerta = { codigo: string; nivel: string; estado: string; detalle: string };
    for (;;) {
      const abiertasAhora = ((await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas as Alerta[]).filter((x) => x.estado === 'Abierta');
      const alerta = abiertasAhora[0];
      if (!alerta) break;
      const tarjeta = revisor.getByRole('listitem', { name: `Alerta ${alerta.codigo}` }).filter({ hasText: alerta.detalle });
      const esRoja = alerta.nivel === 'Roja';
      // Lo que la interfaz oculta: el revisor no ve "Aceptar" en una roja.
      if (esRoja) await expect(tarjeta.getByRole('button', { name: 'Aceptar' })).toHaveCount(0);
      await tarjeta.getByRole('button', { name: esRoja ? 'Rechazar' : 'Aceptar' }).click();
      await tarjeta.getByLabel('Comentario').fill(esRoja ? 'Diferencia real, se aprueba en rojo.' : 'Revisado: correcto.');
      await tarjeta.getByRole('button', { name: esRoja ? 'Confirmar: rechazar' : 'Confirmar: aceptar' }).click();
      await expect(tarjeta).toContainText(/Decidida por/);
    }
    await expect(revisor.getByText('Sin alertas abiertas.')).toBeVisible();

    const despues = (await panel.json(`/api/viajes/${viajeId}/alertas`)).alertas as { estado: string; decididaPorNombre: string | null }[];
    expect(despues.filter((a) => a.estado === 'Abierta')).toHaveLength(0);
    expect(despues.some((a) => a.decididaPorNombre === admin.nombre)).toBe(true);
    expect(despues.some((a) => a.decididaPorNombre === usuario('revisor').nombre)).toBe(true);
  });

  let saldoCalculado = 0;
  await test.step('10. Aprobar en rojo con justificación → el saldo de la conductora cambia según la conciliación', async () => {
    const conciliacion = await panel.json(`/api/viajes/${viajeId}/conciliacion`);
    saldoCalculado = conciliacion.saldoViajeCalculado;
    expect(saldoCalculado, 'el escenario necesita un viaje a favor de la conductora').toBeGreaterThan(63_500);
    const saldoAntes = (await panel.json(`/api/conductores/${conductorId}`)).saldo;

    await page.reload();
    await abrirDetalleViaje(page, PLACA);
    await page.getByRole('button', { name: 'Aprobar en rojo…' }).click();
    const region = page.getByRole('region', { name: 'Aprobar en rojo' });
    await region.getByLabel('Justificación').fill('Se aprueba con la diferencia de peajes conversada con la conductora.');
    await region.getByRole('button', { name: 'Aprobar en rojo' }).click();
    await expect(page.getByText('Aprobado en rojo')).toBeVisible();

    const viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.estado).toBe('Aprobado');
    expect(viaje.saldoViaje).toBe(saldoCalculado);
    expect(viaje.pendiente).toBe(saldoCalculado - 63_500); // la FIFO compensa el saldo inicial
    expect((await panel.json(`/api/conductores/${conductorId}`)).saldo).toBe(saldoAntes + saldoCalculado);
  });

  await test.step('11. Descargar el expediente PDF y JSON, y "Verificar" dice que coincide', async () => {
    const expediente = page.getByRole('region', { name: 'Expediente del viaje' });
    await expect(expediente).toBeVisible();
    for (const [enlace, tipo] of [['Descargar PDF', 'application/pdf'], ['Descargar JSON', 'application/json']] as const) {
      const href = await expediente.getByRole('link', { name: enlace }).getAttribute('href');
      const r = await panel.get(href!);
      expect(r.status()).toBe(200);
      expect(r.headers()['content-type']).toContain(tipo);
      expect((await r.body()).length).toBeGreaterThan(500);
    }
    await expediente.getByRole('button', { name: 'Verificar' }).click();
    await expect(expediente.getByText('El expediente verifica')).toBeVisible();
    expect((await panel.json(`/api/viajes/${viajeId}/expediente/verificar`)).coincide).toBe(true);
  });

  await test.step('12. Un pago parcial y otro por el resto → Saldado; un descuento de nómina aparte no lo cambia', async () => {
    const pendiente = saldoCalculado - 63_500;
    const registrar = async (tipo: 'PagoEmpresa' | 'DescuentoNomina', valor: number) => {
      await page.getByRole('button', { name: 'Registrar pago o descuento' }).click();
      await page.getByLabel('Tipo').selectOption(tipo);
      await llenarMonto(page.getByLabel('Valor'), valor);
      await page.getByRole('button', { name: 'Guardar', exact: true }).click();
      await expect(page.getByRole('heading', { name: 'Registrar pago o descuento' })).toBeHidden();
    };

    await registrar('PagoEmpresa', 200_000);
    let viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.estado).toBe('Aprobado');
    expect(viaje.pendiente).toBe(pendiente - 200_000);

    await registrar('PagoEmpresa', pendiente - 200_000);
    await expect(page.getByText('Saldado', { exact: true })).toBeVisible();
    viaje = await panel.json(`/api/viajes/${viajeId}`);
    expect(viaje.estado).toBe('Saldado');
    expect(viaje.pendiente).toBe(0);
    expect((await panel.json(`/api/conductores/${conductorId}`)).saldo).toBe(0);

    await registrar('DescuentoNomina', 10_000);
    expect((await panel.json(`/api/viajes/${viajeId}`)).estado).toBe('Saldado');
    expect((await panel.json(`/api/conductores/${conductorId}`)).saldo).toBe(10_000);
  });

  await test.step('13. Responder un reporte de la conductora', async () => {
    const reporteItem = await conductora.crearReporte({
      Tipo: 'TrasladoFaltante', ViajeLookupId: viajeItem, Valor: 50_000, Fecha: '2026-11-03T05:00:00Z', Nota: 'Falta un giro de 50.000',
    });
    await api.sincronizar();
    await irA(page, 'Reportes');
    const tarjeta = page.getByRole('listitem').filter({ hasText: CONDUCTORA });
    await expect(tarjeta).toContainText('Falta un giro de 50.000');
    await tarjeta.getByLabel('Respuesta para el conductor').fill('El giro se hizo el 4 de noviembre; revisa tu cuenta.');
    await tarjeta.getByRole('button', { name: 'Responder y marcar atendido' }).click();
    await expect(tarjeta).toBeHidden(); // la vista muestra los pendientes

    const reportes = await panel.json('/api/reportes-conductores?estado=Atendido');
    expect(JSON.stringify(reportes)).toContain('El giro se hizo el 4 de noviembre');
    await api.sincronizar(); // publica la respuesta
    expect((await api.elemento('Reportes', reporteItem)).campos.Respuesta).toContain('El giro se hizo');
  });

  await test.step('14. Auditoría: cada paso dejó su registro; descargar el consolidado en Excel', async () => {
    const acciones = [
      'SegundoFactorExitoso', 'ConductorCreado', 'SaldoInicialRegistrado', 'CuentaMicrosoftVinculada', 'VehiculoCreado',
      'ViajeAbiertoDesdeApp', 'TrasladoRegistrado', 'SoporteRecibido', 'SoporteAceptado', 'SoporteRechazado',
      'ViajeEnviadoARevisionDesdeApp', 'PlanillaGuardada', 'JustificacionRegistrada', 'AlertaDecidida', 'ViajeCerrado',
      'ExpedienteGenerado', 'PagoRegistrado', 'ReporteConductorRecibido', 'ReporteConductorAtendido',
    ];
    for (const accion of acciones) {
      const r = await panel.json(`/api/auditoria?pagina=1&tamano=50&accion=${accion}`);
      expect(r.totalCount, `auditoría de ${accion}`).toBeGreaterThan(0);
    }
    expect((await panel.json('/api/auditoria?pagina=1&tamano=50&accion=TrasladoRegistrado')).totalCount).toBe(2);
    expect((await panel.json('/api/auditoria?pagina=1&tamano=50&accion=PagoRegistrado')).totalCount).toBe(3);

    await irA(page, 'Auditoría');
    const tabla = page.getByRole('table');
    for (const accion of ['ReporteConductorAtendido', 'PagoRegistrado', 'ViajeCerrado']) {
      await expect(fila(tabla, accion).first()).toBeVisible();
    }

    await irA(page, 'Historial');
    const descarga = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Descargar Consolidado' }).click();
    const archivo = await descarga;
    expect(archivo.suggestedFilename()).toMatch(/\.xlsx$/);
    const ruta = await archivo.path();
    const { statSync, readFileSync } = await import('node:fs');
    expect(statSync(ruta).size).toBeGreaterThan(1_000);
    expect(readFileSync(ruta).subarray(0, 2).toString()).toBe('PK'); // un .xlsx es un ZIP
    expect((await panel.json('/api/auditoria?pagina=1&tamano=50&accion=ConsolidadoDescargado')).totalCount).toBe(1);
  });

  await test.step('15. Cerrar sesión → volver con el botón atrás no muestra datos', async () => {
    await irA(page, 'Viajes');
    await expect(page.getByText(PLACA).first()).toBeVisible();
    await page.getByRole('button', { name: 'Cerrar sesión' }).click();
    await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();

    // El panel no tiene rutas en la URL (hallazgo del bloque 10): atrás sale de la aplicación o
    // vuelve a su única entrada. En ningún caso puede mostrar datos.
    await page.goBack();
    if (page.url().startsWith(URL_FRONTEND)) {
      await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
    }
    await expect(page.getByText(PLACA)).toHaveCount(0);
    await expect(page.getByText(CONDUCTORA)).toHaveCount(0);

    await page.goForward().catch(() => undefined);
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Iniciar sesión' })).toBeVisible();
    await expect(page.getByText(PLACA)).toHaveCount(0);
    expect((await page.request.get('/api/viajes')).status()).toBe(401);
  });
});
