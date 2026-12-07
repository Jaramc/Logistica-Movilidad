import { aprobarViaje, prepararViajeDeApp, sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { test, expect } from '../../soporte/fixtures';
import { TEXTOS_RAROS } from '../../soporte/fuzz';
import { Guardias } from '../../soporte/guardias';
import { leerPdf } from '../../soporte/pdf';

/**
 * Bloque 6: entradas raras con sentido (montos, fechas, placas, cédulas, textos) por la API y desde la
 * app del conductor, y los hallazgos que dejó el fuzz. @api: no usa navegador.
 */

test.use({ semillaPorPrueba: true });

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

// Los 5xx de un hallazgo se comprueban por su código; con unos guardias propios no ensucian la prueba.
const sesion = (usuario: (rol: 'administrador') => Parameters<typeof sesionApi>[1], api: Parameters<typeof sesionApi>[2]) =>
  sesionApi(new Guardias(), usuario('administrador'), api);

test('textos raros en un viaje completo: se guardan, se aprueba y el expediente sale', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  const item = await c.abrirViaje({ placa: 'EEA101', origen: 'ÑANDÚ 🚛', destino: '‮مرحبا‬', cliente: "'; DROP TABLE viajes; --", manifiesto: 'a\u0001\u001b[31mb' });
  await c.subirSoporte({ viaje: item, tipo: 'ReciboInformal', valor: 30_000, categoria: 'OTROS', archivo: 'recibo_01.jpg', nota: 'A'.repeat(10_000), nombreVendedor: '👩‍👩‍👧 ñ', documentoVendedor: '   ' });
  await c.crearReporte({ Tipo: 'Otro', ViajeLookupId: item, Nota: '💥'.repeat(400) });
  await api.sincronizar();
  const viajeId = (await (await admin.get('/api/viajes?placa=EEA101')).json()).items[0].id as number;
  for (const [nombre, texto] of TEXTOS_RAROS) {
    if (texto.length > 200 || texto.includes('\uD800')) continue;
    const r = await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio: 'Efectivo', nota: texto });
    expect(r.status(), `${nombre}: ${await r.text()}`).toBe(201);
    expect((await r.json()).nota, nombre).toBe(texto.trim() || null);
  }
  await c.enviarARevision(item);
  await api.sincronizar();
  await prepararViajeDeApp(admin, viajeId, 'Aceptar');
  await aprobarViaje(admin, viajeId);
  expect((await (await admin.get(`/api/viajes/${viajeId}`)).json()).expedientePendiente).toBe(false);
  const { texto } = leerPdf(await (await admin.get(`/api/viajes/${viajeId}/expediente.pdf`)).body());
  expect(texto).toContain('ÑANDÚ');
  expect(texto.replace(/\s/g, '')).toContain("';DROPTABLEviajes;--");
  expect((await (await admin.get(`/api/viajes/${viajeId}/expediente/verificar`)).json()).coincide).toBe(true);
  await admin.cerrar();
});

test('montos fuera de rango: 4xx y nada guardado', { tag: '@api' }, async ({ api, usuario, guardias, conductor, semilla }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  const id = semilla.conductores[0]!.id;
  for (const valor of [-1, 0, 20_000_001, 1e12, 1e14, '1.234,5', '1,234.5', null]) {
    for (const [ruta, cuerpo] of [
      [`/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor, medio: 'Giro' }],
      [`/api/viajes/${viajeId}/justificaciones`, { categoria: 'PARQUEO', valor, texto: 'x' }],
      [`/api/conductores/${id}/pagos`, { viajeId: null, tipo: 'PagoEmpresa', valor, fecha: '2026-11-02' }],
    ] as const) {
      const r = await admin.enviar('POST', ruta, cuerpo);
      expect([400, 409, 422], `${ruta} ${valor}: ${r.status()}`).toContain(r.status());
    }
  }
  expect((await (await admin.get(`/api/viajes/${viajeId}`)).json()).traslados).toEqual([]);
  expect((await (await admin.get(`/api/conductores/${id}`)).json()).saldo).toBe(0);
  await admin.cerrar();
});

test('placas y cédulas: formato inválido es 422; minúsculas, guiones y espacios se normalizan sin duplicar', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const crear = async (ruta: string, cuerpo: unknown) => (await admin.enviar('POST', ruta, cuerpo)).status();
  for (const placa of ['ABC12', 'AB1234', 'ABC1234', 'ÁBC123', 'ABC１２３', '', '   ', '123ABC']) expect(await crear('/api/vehiculos', { placa, tipo: 'x' }), placa).toBe(422);
  expect(await crear('/api/vehiculos', { placa: 'fzz 123', tipo: 'x' })).toBe(201);
  for (const placa of ['FZZ123', ' fzz-123 ', 'Fzz123']) expect(await crear('/api/vehiculos', { placa, tipo: 'x' }), placa).toBe(409);
  for (const cedula of ['12345', '1234567890123', '12.345.678', ' 12345678 ', '١٢٣٤٥٦٧٨', '1234567a', '-1234567', '']) {
    expect(await crear('/api/conductores', { nombreCompleto: 'X Y', cedula }), cedula).toBe(422);
  }
  expect(await crear('/api/conductores', { nombreCompleto: 'X Y', cedula: '87654321' })).toBe(201);
  expect(await crear('/api/conductores', { nombreCompleto: 'X Z', cedula: '87654321' })).toBe(409);
  await admin.cerrar();
});

test('fechas: imposibles, futuras y fin antes del inicio se rechazan', { tag: '@api' }, async ({ api, usuario, guardias, conductor, semilla }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  const estado = async (ruta: string, cuerpo: unknown) => (await admin.enviar('POST', ruta, cuerpo)).status();
  for (const [fecha, codigo] of [['2026-02-31', 400], ['2026-13-01', 400], ['31/12/2026', 400], ['2026-11-02T23:00:00-05:00', 400], ['2999-01-01', 422]] as const) {
    expect(await estado(`/api/viajes/${viajeId}/traslados`, { fecha, valor: 1_000, medio: 'Giro' }), fecha).toBe(codigo);
    expect(await estado('/api/viajes', { conductorId: semilla.conductores[1]!.id, vehiculoId: semilla.vehiculos[1]!.id, origen: 'A', destino: 'B', cliente: 'C', flete: 1, fechaInicio: fecha }), fecha).toBe(codigo);
  }
  const planilla = { viajeId, origen: 'A', destino: 'B', fechaInicial: '2026-11-05', fechaFinal: '2026-11-01', flete: 1, anticipo: 0, gastos: [{ concepto: 'PEAJES', valor: 1 }] };
  expect(await estado('/api/Planillas', planilla)).toBe(422);
  for (const filtro of ['/api/viajes', '/api/Planillas', '/api/auditoria']) expect((await admin.get(`${filtro}?desde=2026-11-05&hasta=2026-11-01`)).status(), filtro).toBe(422);
  await admin.cerrar();
});

test('cambio de día entre Colombia y UTC: la fecha de inicio que llega de la app es la de Colombia', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador'), api);
  const c = conductor(1);
  await c.crearPerfil();
  // 2 de noviembre a las 04:59 UTC todavía es 1 de noviembre a las 23:59 en Colombia.
  await c.abrirViaje({ placa: 'EEA101', fechaInicio: '2026-11-02T04:59:00Z' });
  await api.sincronizar();
  expect((await (await admin.get('/api/viajes?placa=EEA101')).json()).items[0].fechaInicio).toBe('2026-11-01');
  await admin.cerrar();
});

// ------------------------------------------------------------------ hallazgos

test('H16 · los errores de los controladores usan application/problem+json', { tag: '@api' }, async ({ api, usuario }) => {
  const admin = await sesion(usuario, api);
  const tipos = [await admin.get('/api/viajes/999999'), await admin.enviar('POST', '/api/vehiculos', {})].map((r) => r.headers()['content-type']);
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H16: [Produces("application/json")] cambia el Content-Type de los ProblemDetails.');
  for (const t of tipos) expect(t).toContain('application/problem+json');
});

test('H17 · un monto que se redondea a 0 es 422, no 500', { tag: '@api' }, async ({ api, usuario, conductor, semilla }) => {
  const admin = await sesion(usuario, api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  const respuestas = [
    await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 0.001, medio: 'Giro' }),
    await admin.enviar('POST', `/api/viajes/${viajeId}/justificaciones`, { categoria: 'PARQUEO', valor: 0.001, texto: 'x' }),
    await admin.enviar('POST', `/api/conductores/${semilla.conductores[0]!.id}/pagos`, { viajeId: null, tipo: 'PagoEmpresa', valor: 0.001, fecha: '2026-11-02' }),
  ];
  // Desde H04, la violación del CHECK ya no es 500 sino un 422 genérico ("Los datos no cumplen una
  // regla del sistema"). Lo esperado es el 422 de la validación, que dice que el valor debe ser mayor que 0.
  const resultados = await Promise.all(respuestas.map(async (r) => ({ estado: r.status(), mayorQueCero: /mayor que (0|cero)/.test(await r.text()) })));
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H17: 0,001 pasa "mayor que 0", se redondea a 0,00 y la restricción de la base lo rechaza (422 genérico; antes de H04, 500).');
  expect(resultados).toEqual(Array(3).fill({ estado: 422, mayorQueCero: true }));
});

test('H18 · un carácter NUL en un texto es 4xx, no 500 ni 503', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesion(usuario, api);
  const anonimo = await ClienteHttp.crear(new Guardias());
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const t = 'a\u0000b';
  const estados = {
    login: (await anonimo.login(t, 'x')).status(),
    traslado: (await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio: 'Giro', nota: t })).status(),
    conductor: (await admin.enviar('POST', '/api/conductores', { nombreCompleto: t, cedula: '100200300' })).status(),
    filtro: (await admin.get('/api/viajes?placa=%00')).status(),
  };
  await admin.cerrar();
  await anonimo.cerrar();
  test.fail(marcarHallazgo, 'H18: PostgreSQL no admite U+0000: 500 al guardar y 503 en los filtros y en el inicio de sesión sin autenticar.');
  for (const [donde, estado] of Object.entries(estados)) expect([400, 401, 422], `${donde}: ${estado}`).toContain(estado);
});

test('H19 · páginas y fechas extremas en los listados son 4xx o una lista vacía', { tag: '@api' }, async ({ api, usuario, semilla }) => {
  const admin = await sesion(usuario, api);
  const malos: string[] = [];
  for (const ruta of [
    '/api/viajes?pagina=2147483647&tamano=100', '/api/Planillas?pagina=2147483647&tamano=100', '/api/auditoria?pagina=2147483647&tamano=100',
    `/api/conductores/${semilla.conductores[0]!.id}/movimientos?pagina=2147483647&tamano=100`,
    '/api/auditoria?desde=0001-01-01&hasta=9999-12-31', '/api/Planillas/descargar-consolidado?desde=9999-12-31&hasta=9999-12-31',
  ]) {
    const estado = (await admin.get(ruta)).status();
    if (estado >= 500) malos.push(`${ruta} → ${estado}`);
  }
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H19: la página se desborda (503) y las fechas extremas revientan al pasar a UTC (500).');
  expect(malos).toEqual([]);
});

test('H20 · el medio del traslado solo puede ser Transferencia, Efectivo o Giro', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesion(usuario, api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const estados: Record<string, number> = {};
  for (const medio of ['99', '-1', '0', 'Transferencia,Efectivo']) {
    estados[medio] = (await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 1_000, medio })).status();
  }
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H20: Enum.TryParse acepta números y listas: se guarda un traslado con medio "99".');
  expect(estados).toEqual({ '99': 422, '-1': 422, '0': 422, 'Transferencia,Efectivo': 422 });
});

test('H21 · un pago o un saldo inicial no puede ser futuro, ni un traslado de 1900', { tag: '@api' }, async ({ api, usuario, conductor, semilla }) => {
  const admin = await sesion(usuario, api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const id = semilla.conductores[1]!.id;
  const estados = {
    pagoFuturo: (await admin.enviar('POST', `/api/conductores/${id}/pagos`, { viajeId: null, tipo: 'PagoEmpresa', valor: 1_000, fecha: '2999-01-01' })).status(),
    saldoFuturo: (await admin.enviar('POST', `/api/conductores/${semilla.conductores[2]!.id}/saldo-inicial`, { valor: 1_000, fechaCorte: '2999-01-01', justificacion: 'x' })).status(),
    trasladoDe1900: (await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '1900-01-01', valor: 1_000, medio: 'Giro' })).status(),
  };
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H21: pagos y saldos iniciales aceptan 2999; traslados y pagos, el año 1 y 1900.');
  expect(estados).toEqual({ pagoFuturo: 422, saldoFuturo: 422, trasladoDe1900: 422 });
});

test('H22 · reabrir con un motivo largo es 200 o 422, no 500', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesion(usuario, api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101', conPlanilla: true });
  await prepararViajeDeApp(admin, viajeId, 'Aceptar');
  await aprobarViaje(admin, viajeId);
  const r = await admin.enviar('POST', `/api/viajes/${viajeId}/reabrir`, { motivo: 'x'.repeat(260) });
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H22: el motivo no tiene máximo y, con el texto de la reversión, no cabe en movimientos_saldo.justificacion (300).');
  expect([200, 422]).toContain(r.status());
});

test('H24 · un soporte que falla al sincronizar no se pierde en silencio', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesion(usuario, api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101' });
  await api.sincronizar();
  const item = await c.subirSoporte({ viaje, tipo: 'ReciboPOS', valor: 10_000, categoria: 'OTROS', archivo: 'recibo_01.jpg', nota: 'a\u0000b' });
  await api.sincronizar();
  await api.sincronizar();
  const viajeId = (await (await admin.get('/api/viajes?placa=EEA101')).json()).items[0].id;
  const recibidos = (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes.length as number;
  const aviso = (await api.elemento('Soportes', item)).campos.MotivoRechazo;
  const detenidos = (await (await admin.get('/api/sharepoint/detenidos')).json()).length as number;
  const error = (await (await admin.get('/api/sharepoint/estado')).json()).ultimoError;
  await admin.cerrar();
  expect(recibidos > 0 || !!aviso || detenidos > 0 || !!error, 'el soporte entró, o alguien se entera de que no entró').toBe(true);
});

test('H25 · un flete vacío o ilegible de la app no abre el viaje con flete 0', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const admin = await sesion(usuario, api);
  for (const [n, placa, flete] of [[1, 'EEA101', null], [2, 'EEA102', 1e300]] as const) {
    await conductor(n).crearPerfil();
    await conductor(n).abrirViaje({ placa, extra: { Flete: flete } });
  }
  await api.sincronizar();
  const viajes = (await (await admin.get('/api/viajes')).json()).items as { placa: string; flete: number }[];
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H25: un flete vacío o que no se puede leer se toma como 0 y el viaje se abre sin aviso (el 10 % del conductor sale en 0).');
  expect(viajes.filter((v) => v.flete === 0).map((v) => v.placa)).toEqual([]);
});

test('H26 · un ajuste de 0 no crea un movimiento', { tag: '@api' }, async ({ api, usuario, semilla }) => {
  const admin = await sesion(usuario, api);
  const estado = (await admin.enviar('POST', `/api/conductores/${semilla.conductores[0]!.id}/ajustes`, { valor: 0, justificacion: 'x' })).status();
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H26: un ajuste de 0 (o 0,001) queda como movimiento de $0 en la cuenta.');
  expect(estado).toBe(422);
});

test('H28 · un texto con solo espacios invisibles cuenta como vacío', { tag: '@api' }, async ({ api, usuario, conductor, semilla }) => {
  const admin = await sesion(usuario, api);
  const aceptados: string[] = [];
  let cedula = 100_200_300;
  // Espacio duro, espacio ideográfico, ancho cero, unión de palabras, BOM y relleno de hangul.
  for (const invisible of ['\u00A0', '\u3000', '\u200B', '\u2060', '\uFEFF', '\u3164']) {
    const codigo = `U+${invisible.charCodeAt(0).toString(16).toUpperCase().padStart(4, '0')}`;
    const viaje = { conductorId: semilla.conductores[1]!.id, vehiculoId: semilla.vehiculos[1]!.id, origen: 'A', destino: 'B', cliente: 'C', flete: 1_000, fechaInicio: '2026-11-02' };
    for (const campo of ['origen', 'destino']) {
      if ((await admin.enviar('POST', '/api/viajes', { ...viaje, [campo]: invisible })).status() !== 422) aceptados.push(`${campo} ${codigo}`);
    }
    if ((await admin.enviar('POST', '/api/conductores', { nombreCompleto: invisible, cedula: String(cedula++) })).status() !== 422) aceptados.push(`nombre ${codigo}`);
  }
  await conductor(1).crearPerfil();
  await conductor(1).abrirViaje({ placa: 'EEA101', origen: '\u200B' });
  await api.sincronizar();
  if ((await (await admin.get('/api/viajes?placa=EEA101')).json()).items.length > 0) aceptados.push('origen U+200B desde la app');
  await admin.cerrar();
  test.fail(marcarHallazgo, 'H28: los espacios de ancho cero pasan NotEmpty y Trim: quedan orígenes, destinos y nombres que se ven vacíos.');
  expect(aceptados).toEqual([]);
});
