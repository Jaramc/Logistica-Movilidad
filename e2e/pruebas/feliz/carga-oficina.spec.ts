import { test, expect } from '../../soporte/fixtures';
import { ApiPanel, abrirDetalleViaje, fila, irA, llenarMonto, pestana } from '../../soporte/panel';

/**
 * La oficina abre un viaje y carga los soportes que el conductor mandó por WhatsApp: tres fotos (una factura con
 * QR de prueba), pasan por la lectura y las alertas, quien los cargó no puede aceptarlos, otra persona los acepta y
 * el saldo, el perfil del conductor y el expediente dicen "Cargado por la oficina". Datos y fotos ficticios.
 */
test.use({ rol: 'revisor', semillaPorPrueba: true });

test('la oficina abre un viaje, carga tres soportes y otra persona los acepta', async ({ page, api, semilla, conductor, abrirSesion, guardias }) => {
  test.setTimeout(180_000);
  const revisor = new ApiPanel(page, guardias);
  const conductora = conductor(1);
  const datosConductora = semilla.conductores[0]!;
  const vehiculo = semilla.vehiculos[0]!;
  const perfilItem = await conductora.crearPerfil();
  let viajeId = 0;

  await test.step('1. Abrir el viaje desde el panel: liquidación con soportes y anticipo inicial', async () => {
    await page.goto('/');
    await irA(page, 'Viajes');
    await page.getByRole('button', { name: 'Abrir viaje' }).click();
    await page.getByRole('combobox', { name: /^Conductor/ }).selectOption(String(datosConductora.id));
    await page.getByRole('combobox', { name: /^Vehículo/ }).selectOption(String(vehiculo.id));
    await page.getByLabel(/^Cliente/).fill('CLIENTE OFICINA E2E');
    await page.getByLabel(/^Origen/).fill('MEDELLIN');
    await page.getByLabel(/^Destino/).fill('BOGOTA');
    await llenarMonto(page.getByLabel('Flete'), 3_000_000);
    await llenarMonto(page.getByLabel(/Anticipo inicial/), 500_000);
    await page.getByRole('radio', { name: /Con los soportes/ }).check();
    const botones = page.getByRole('button', { name: 'Abrir viaje' });
    await botones.last().click();
    await expect(page.getByText('Nuevo viaje creado')).toBeVisible();

    const bandeja = await revisor.json(`/api/viajes?pagina=1&tamano=20&placa=${vehiculo.placa}`);
    viajeId = bandeja.items[0].id;
    const viaje = await revisor.json(`/api/viajes/${viajeId}`);
    expect(viaje).toMatchObject({ canalCreacion: 'Panel', modoLiquidacion: 'Soportes', anticipoTraslados: 500_000 });
  });

  await test.step('2. Agregar soportes: tres fotos que llegaron por WhatsApp', async () => {
    await abrirDetalleViaje(page, vehiculo.placa);
    await expect(page.getByText('Creado por la oficina')).toBeVisible();
    await pestana(page, 'Soportes');
    await page.getByRole('button', { name: 'Agregar soportes' }).click();
    const carga = page.getByRole('region', { name: 'Agregar soportes' });
    await carga.getByLabel('¿Cómo llegaron?').selectOption('WhatsApp');
    await carga.getByTestId('entrada-soportes').setInputFiles([
      { name: 'factura.jpg', mimeType: 'image/jpeg', buffer: await api.archivo('factura_qr_01.jpg') },
      { name: 'peaje.jpg', mimeType: 'image/jpeg', buffer: await api.archivo('peaje_01.jpg') },
      { name: 'recibo.jpg', mimeType: 'image/jpeg', buffer: await api.archivo('recibo_01.jpg') },
    ]);
    const grupos = carga.getByTestId('grupo-soporte');
    await expect(grupos).toHaveCount(3);
    const valores: [string, number][] = [['Factura electrónica', 120_000], ['Tiquete de peaje', 18_700], ['Recibo informal', 30_000]];
    for (const [i, [tipo, valor]] of valores.entries()) {
      const grupo = grupos.nth(i);
      await grupo.getByLabel('Tipo').selectOption({ label: tipo });
      await llenarMonto(grupo.getByLabel('Valor que declaró el conductor'), valor);
    }
    await carga.getByRole('button', { name: 'Cargar 3 soportes' }).click();
    await expect(carga.getByText('Cargado. Queda en la cola de lectura.')).toHaveCount(3);
    await carga.getByRole('button', { name: 'Listo' }).click();
  });

  await test.step('3. La lectura corre: QR de la factura, etiqueta y alerta A18; quien cargó no puede aceptar', async () => {
    const ciclo = await api.sincronizar();
    expect(ciclo.soportesLeidos).toBe(3);
    await page.reload();
    await irA(page, 'Viajes');
    await abrirDetalleViaje(page, vehiculo.placa);
    await pestana(page, 'Soportes');
    const factura = fila(page, 'Factura electrónica');
    await expect(factura).toContainText('Cargado por la oficina · WhatsApp');
    await expect(factura).toContainText('por QR');
    await expect(factura.getByRole('button', { name: 'Aceptar' })).toBeDisabled();

    const soportes = (await revisor.json(`/api/viajes/${viajeId}/soportes`)).soportes as { marcas: { tipo: string }[]; cargadoPorUsted: boolean }[];
    expect(soportes).toHaveLength(3);
    for (const s of soportes) {
      expect(s.cargadoPorUsted).toBe(true);
      expect(s.marcas.map((m) => m.tipo)).toContain('A18');
    }
  });

  await test.step('4. Otra persona (la administradora) acepta los tres, decide las alertas, digita la planilla y aprueba', async () => {
    const otra = await abrirSesion('administrador');
    const admin = new ApiPanel(otra, guardias);
    await otra.goto('/');
    await irA(otra, 'Viajes');
    await abrirDetalleViaje(otra, vehiculo.placa);
    await pestana(otra, 'Soportes');
    for (const tipo of ['Factura electrónica', 'Tiquete de peaje', 'Recibo informal']) {
      const f = fila(otra, tipo);
      await f.getByRole('button', { name: 'Aceptar' }).click();
      const dialogo = otra.getByRole('form', { name: 'Aceptar soporte' });
      const justificacion = dialogo.getByLabel(/Justificación/);
      if (await justificacion.isVisible()) await justificacion.fill('Coincide con lo que mandó el conductor.');
      await dialogo.getByRole('button', { name: 'Confirmar aceptación' }).click();
      await expect(f).toContainText('Aceptado');
    }

    // La planilla en papel la digita la oficina (como en cualquier viaje); aquí va por la API.
    // El día de Colombia, no el de UTC: después de las 7 p. m. el de UTC ya es mañana y el servidor lo rechaza.
    const hoy = new Date(semilla.ahora).toLocaleDateString('en-CA', { timeZone: 'America/Bogota' });
    const guardar = await admin.enviar('POST', '/api/Planillas', {
      viajeId, origen: 'MEDELLIN', destino: 'BOGOTA', fechaInicial: hoy, fechaFinal: hoy,
      flete: 3_000_000, anticipo: 500_000, placa: vehiculo.placa,
      gastos: [
        { concepto: 'ACPM', valor: 120_000, etiqueta: null, descripcion: null },
        { concepto: 'PEAJES', valor: 18_700, etiqueta: null, descripcion: null },
        { concepto: 'OTROS', valor: 30_000, etiqueta: null, descripcion: null },
      ],
    });
    expect(guardar.status(), await guardar.text()).toBeLessThan(300);

    const alertas = (await admin.json(`/api/viajes/${viajeId}/alertas`)).alertas as { id: number; codigo: string; nivel: string; estado: string; version: number }[];
    for (const a of alertas.filter((x) => x.estado === 'Abierta' && x.codigo !== 'A18')) {
      const r = await admin.enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision: 'Aceptar', comentario: 'Revisado en la prueba', version: a.version });
      expect(r.status(), await r.text()).toBe(200);
    }
    const semaforo = (await admin.json(`/api/viajes/${viajeId}`)).semaforo as string;
    // A18 sigue abierta (es informativa) y no impide aprobar.
    const aprobar = await admin.enviar('POST', `/api/viajes/${viajeId}/aprobar`, semaforo === 'Rojo' ? { justificacion: 'Aprobado en la prueba' } : {});
    expect(aprobar.status(), await aprobar.text()).toBe(200);
    await otra.close();
  });

  await test.step('5. Saldo, perfil del conductor y expediente con la marca "Cargado por la oficina"', async () => {
    const viaje = await revisor.json(`/api/viajes/${viajeId}`);
    expect(viaje.estado).toBe('Aprobado');
    expect(viaje.saldoViaje).not.toBeNull();

    await api.expedientesPendientes();
    const json = await revisor.get(`/api/viajes/${viajeId}/expediente.json`);
    expect(json.status()).toBe(200);
    const expediente = JSON.parse(await json.text());
    expect(expediente.soportes).toHaveLength(3);
    for (const s of expediente.soportes) expect(s).toMatchObject({ origen: 'CargadoPorOficina', canalRecepcion: 'WhatsApp' });
    const pdf = await revisor.get(`/api/viajes/${viajeId}/expediente.pdf`);
    expect(pdf.status()).toBe(200);

    await api.sincronizar();
    const perfil = await api.elemento('Perfiles', perfilItem);
    expect(String(perfil.campos.UltimosMovimientos)).toContain('Cargado por la oficina · WhatsApp');
  });
});
