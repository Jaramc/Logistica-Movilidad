import type { APIResponse } from '@playwright/test';
import type { ApiE2E } from '../../soporte/apiE2E';
import { esperarDetenidas, retener } from '../../soporte/bloqueos';
import type { ClienteHttp } from '../../soporte/clienteHttp';
import type { Conductor } from '../../soporte/conductor';
import { prepararViajeDeApp, sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { Guardias } from '../../soporte/guardias';

/**
 * Bloque 8: dos personas (o una persona y la sincronización) sobre el mismo viaje, por la API. Donde el
 * orden importa, un bloqueo retenido en la base detiene una petición a la mitad mientras pasa la otra.
 */

test.use({ semillaPorPrueba: true });

const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

const estados = (rs: APIResponse[]) => rs.map((r) => r.status()).sort();
const json = async (c: ClienteHttp, ruta: string) => (await c.get(ruta)).json();
const traslado = { fecha: '2026-11-02', valor: 1_000, medio: 'Giro' };

/**
 * Viaje en revisión listo para aprobar, con un peaje de 18.700 leído y sin aceptar. La planilla declara
 * ese peaje y otro gasto sin soporte. Con `cuadrada`, la planilla cuadra en cuanto se acepte el peaje, y
 * una foto repetida (A04, ya decidida) deja el viaje en rojo antes y después.
 */
async function viajeConPeajeSinAceptar(c: Conductor, api: ApiE2E, admin: ClienteHttp, cuadrada = false) {
  await c.crearPerfil();
  const item = await c.abrirViaje({ placa: 'EEA101' });
  await c.subirSoporte({ viaje: item, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
  if (cuadrada) await c.subirSoporte({ viaje: item, tipo: 'TiquetePeaje', valor: 18_700, categoria: 'PEAJES', archivo: 'peaje_01.jpg' });
  await c.enviarARevision(item);
  await api.sincronizar();
  const viajeId = (await json(admin, '/api/viajes?placa=EEA101')).items[0].id as number;
  const guardar = await admin.enviar('POST', '/api/Planillas', {
    viajeId, origen: 'A', destino: 'B', fechaInicial: '2026-11-01', fechaFinal: '2026-11-05', flete: 3_000_000, anticipo: 0, placa: 'EEA101',
    gastos: [{ concepto: 'PEAJES', valor: 18_700 }, cuadrada ? { concepto: 'PORCENTAJE', valor: 300_000 } : { concepto: 'CARGUE', valor: 900_000 }],
  });
  expect(guardar.status(), await guardar.text()).toBe(201);
  expect((await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, traslado)).status()).toBe(201);
  for (const a of (await json(admin, `/api/viajes/${viajeId}/alertas`)).alertas.filter((x: { estado: string }) => x.estado === 'Abierta')) {
    expect((await admin.enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision: 'Aceptar', comentario: 'x', version: a.version })).status()).toBe(200);
  }
  const soporte = ((await json(admin, `/api/viajes/${viajeId}/soportes`)).soportes as { id: number; version: number }[]).sort((x, y) => x.id - y.id)[0]!;
  const aceptar = (cliente: ClienteHttp) => cliente.enviar('POST', `/api/soportes/${soporte.id}/aceptar`, { valorAceptado: null, justificacion: null, version: soporte.version });
  const aprobar = (cliente: ClienteHttp) => cliente.enviar('POST', `/api/viajes/${viajeId}/aprobar`, { justificacion: 'Aprobado en la prueba' });
  return { item, viajeId, conductorId: c.datos.id, aceptar, aprobar };
}

/** El saldo con el que se cerró el viaje es el de su conciliación, que es lo que queda en el expediente. */
async function esperarSaldoCoherente(admin: ClienteHttp, viajeId: number): Promise<void> {
  const viaje = await json(admin, `/api/viajes/${viajeId}`);
  if (viaje.estado !== 'Aprobado' && viaje.estado !== 'Saldado') return;
  const conciliacion = await json(admin, `/api/viajes/${viajeId}/conciliacion`);
  expect(viaje.saldoViaje, 'saldo del cierre frente a la conciliación').toBe(conciliacion.saldoViajeCalculado);
}

test('dos personas: misma alerta, mismo soporte con categorías distintas y la misma aprobación', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const a = await sesionApi(guardias, usuario('administrador'), api);
  const b = await sesionApi(guardias, usuario('administrador', 1), api);
  const c = conductor(1);
  const { viajeId } = await viajeDeApp(c, api, a, { placa: 'EEA101', conPlanilla: true });

  const [soporte] = (await json(a, `/api/viajes/${viajeId}/soportes`)).soportes;
  const aceptaciones = await Promise.all([a, b].map((x, i) => x.enviar('POST', `/api/soportes/${soporte.id}/aceptar`,
    { valorAceptado: null, justificacion: null, categoria: i ? 'PEAJES' : 'CARGUE', version: soporte.version })));
  expect(estados(aceptaciones)).toEqual([200, 409]);
  const ganadora = aceptaciones[0]!.ok() ? 'CARGUE' : 'PEAJES';
  expect((await (aceptaciones[0]!.ok() ? aceptaciones[1]! : aceptaciones[0]!).json()).detail).toContain('modificado por otra persona');
  expect((await json(a, `/api/viajes/${viajeId}/soportes`)).soportes[0].categoriaCorregida).toBe(ganadora);

  await prepararViajeDeApp(a, viajeId, 'Aceptar');
  const alerta = (await json(a, `/api/viajes/${viajeId}/alertas`)).alertas.find((x: { estado: string }) => x.estado === 'Aceptada');
  const decisiones = await Promise.all([a, b].map((x, i) => x.enviar('POST', `/api/viajes/${viajeId}/alertas/${alerta.id}/decidir`,
    { decision: i ? 'Rechazar' : 'Aceptar', comentario: `persona ${i}`, version: alerta.version })));
  expect(estados(decisiones)).toEqual([200, 409]);

  const aprobaciones = await Promise.all([a, b].map((x) => x.enviar('POST', `/api/viajes/${viajeId}/aprobar`, { justificacion: 'x' })));
  expect(estados(aprobaciones)).toEqual([200, 409]);
  const movimientos = (await json(a, `/api/conductores/${c.datos.id}/movimientos?pagina=1&tamano=50`)).items as { tipo: string }[];
  expect(movimientos.filter((m) => m.tipo === 'CierreViaje')).toHaveLength(1);
  expect((await json(a, `/api/viajes/${viajeId}`)).expedientes).toBe(1);
  await esperarSaldoCoherente(a, viajeId);
  await a.cerrar();
  await b.cerrar();
});

test('10 pagos simultáneos: todos entran y el saldo cuadra', { tag: '@api' }, async ({ api, usuario, guardias, semilla }) => {
  const a = await sesionApi(guardias, usuario('administrador'), api);
  const b = await sesionApi(guardias, usuario('administrador', 1), api);
  const id = semilla.conductores[0]!.id;
  const pagos = await Promise.all(Array.from({ length: 10 }, (_, i) => (i % 2 ? a : b).enviar('POST', `/api/conductores/${id}/pagos`, { viajeId: null, tipo: 'DescuentoNomina', valor: 1_000 + i, fecha: '2026-11-02' })));
  expect(new Set(estados(pagos))).toEqual(new Set([pagos[0]!.status()]));
  expect(pagos[0]!.ok()).toBe(true);
  const movimientos = (await json(a, `/api/conductores/${id}/movimientos?pagina=1&tamano=50`)).items as { valor: number; saldoResultante: number }[];
  expect(movimientos).toHaveLength(10);
  expect(movimientos[0]!.saldoResultante).toBe(10_045);
  expect((await json(a, `/api/conductores/${id}`)).saldo).toBe(10_045);
  await a.cerrar();
  await b.cerrar();
});

test('un traslado registrado mientras otra persona aprueba: entra antes del cierre o recibe 409', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const a = await sesionApi(guardias, usuario('administrador'), api);
  const b = await sesionApi(guardias, usuario('administrador', 1), api);
  const v = await viajeConPeajeSinAceptar(conductor(1), api, a);
  // Orden único (docs/bloqueos.md): las dos esperan al conductor; el traslado llegó primero y pasa primero.
  const soltar = await retener(`SELECT 1 FROM conductores WHERE id = ${v.conductorId} FOR NO KEY UPDATE`);
  let registrando!: Promise<APIResponse>;
  let aprobando!: Promise<APIResponse>;
  try {
    registrando = b.enviar('POST', `/api/viajes/${v.viajeId}/traslados`, { ...traslado, valor: 50_000 });
    await esperarDetenidas();
    aprobando = v.aprobar(a);
    await esperarDetenidas(2);
  } finally {
    await soltar();
  }
  expect((await registrando).status()).toBe(201);
  // La aprobación revisa y calcula después de tomar el bloqueo: cierra con los dos traslados.
  expect((await aprobando).status()).toBe(200);
  await esperarSaldoCoherente(a, v.viajeId);
  expect((await b.enviar('POST', `/api/viajes/${v.viajeId}/traslados`, traslado)).status()).toBe(409);
  expect((await json(a, `/api/viajes/${v.viajeId}`)).anticipoTraslados).toBe(51_000);
  await a.cerrar();
  await b.cerrar();
});

// La sincronización sí puede registrar un conflicto en el viaje; lo que eso hace perder es H38.
test('la sincronización corre mientras la administradora aprueba: ningún 409 falso ni datos a medias', { tag: '@api' }, async ({ api, usuario, guardias, conductor }) => {
  const a = await sesionApi(guardias, usuario('administrador'), api);
  const v = await viajeConPeajeSinAceptar(conductor(1), api, a);
  await v.aceptar(a);
  for (let i = 0; i < 6; i++) {
    for (const x of (await json(a, `/api/viajes/${v.viajeId}/alertas`)).alertas.filter((y: { estado: string }) => y.estado === 'Abierta')) {
      await a.enviar('POST', `/api/viajes/${v.viajeId}/alertas/${x.id}/decidir`, { decision: 'Aceptar', comentario: 'x', version: x.version });
    }
    const [, aprobacion] = await Promise.all([api.sincronizar(), v.aprobar(a)]);
    expect(aprobacion.status(), await aprobacion.text()).toBe(200);
    await esperarSaldoCoherente(a, v.viajeId);
    await api.sincronizar();
    expect((await api.elemento('Viajes', v.item)).campos.EstadoSistema).toBe((await json(a, `/api/viajes/${v.viajeId}`)).estado);
    const [, reapertura] = await Promise.all([api.sincronizar(), a.enviar('POST', `/api/viajes/${v.viajeId}/reabrir`, { motivo: 'otra vuelta' })]);
    expect(reapertura.status(), await reapertura.text()).toBe(200);
  }
  expect((await json(a, `/api/conductores/${v.conductorId}`)).saldo).toBe(0);
  await a.cerrar();
});

// ------------------------------------------------------------------ hallazgos

test('H35 · dos traslados o dos justificaciones a la vez no dejan a nadie con un 500', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const b = await sesionApi(new Guardias(), usuario('administrador', 1), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, a, { placa: 'EEA101', conPlanilla: true });
  const obtenidos: number[] = [];
  for (let i = 0; i < 8; i++) {
    obtenidos.push(...(await Promise.all([a, b].map((x) => x.enviar('POST', `/api/viajes/${viajeId}/traslados`, traslado)))).map((r) => r.status()));
  }
  const categorias = (await json(a, `/api/viajes/${viajeId}/conciliacion`)).categorias as { categoria: string; porJustificar: number; justificado: number }[];
  for (const c of categorias.filter((x) => x.porJustificar > 0)) {
    obtenidos.push(...(await Promise.all([a, b].map((x) => x.enviar('POST', `/api/viajes/${viajeId}/justificaciones`, { categoria: c.categoria, valor: c.porJustificar, texto: 'x' })))).map((r) => r.status()));
  }
  // Lo que sí se cumple: nunca se justifica por encima del tope ni queda un traslado que falló.
  const despues = (await json(a, `/api/viajes/${viajeId}/conciliacion`)).categorias as typeof categorias;
  const trasladosGuardados = (await json(a, `/api/viajes/${viajeId}`)).traslados.length as number;
  await a.cerrar();
  await b.cerrar();
  if (despues.some((c) => c.porJustificar < 0)) throw new Error('Se justificó por encima del tope.');
  if (trasladosGuardados !== obtenidos.slice(0, 16).filter((e) => e === 201).length) throw new Error('Traslados guardados distintos de los confirmados.');
  // Corregido con el orden único (docs/bloqueos.md): se ordenan en la fila del conductor y ninguna da 500.
  // Que dos envíos iguales creen dos registros es H39 (idempotencia), en la prueba de abajo.
  expect(obtenidos.filter((e) => e >= 500)).toEqual([]);
});

test('H39 · el mismo envío dos veces a la vez (misma clave) crea un solo traslado y una sola justificación', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, a, { placa: 'EEA101', conPlanilla: true });
  const antes = (await json(a, `/api/viajes/${viajeId}`)).traslados.length as number;
  const clave = { 'Idempotency-Key': crypto.randomUUID() };
  await Promise.all([1, 2].map(() => a.enviar('POST', `/api/viajes/${viajeId}/traslados`, traslado, clave)));
  const categoria = ((await json(a, `/api/viajes/${viajeId}/conciliacion`)).categorias as { categoria: string; porJustificar: number }[])
    .find((x) => x.porJustificar > 2_000)!;
  const otraClave = { 'Idempotency-Key': crypto.randomUUID() };
  const justificacion = { categoria: categoria.categoria, valor: 1_000, texto: 'Doble envío' };
  await Promise.all([1, 2].map(() => a.enviar('POST', `/api/viajes/${viajeId}/justificaciones`, justificacion, otraClave)));
  const traslados = (await json(a, `/api/viajes/${viajeId}`)).traslados.length as number;
  const justificado = ((await json(a, `/api/viajes/${viajeId}/conciliacion`)).categorias as { categoria: string; justificado: number }[])
    .find((x) => x.categoria === categoria.categoria)!.justificado;
  await a.cerrar();
  test.fail(marcarHallazgo, 'H39: la API no reconoce el envío repetido: con el orden único los dos entran y quedan dos registros.');
  expect([traslados - antes, justificado]).toEqual([1, 1_000]);
});

test('H36a · aceptar un soporte mientras otra persona aprueba no deja un saldo viejo', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const b = await sesionApi(new Guardias(), usuario('administrador', 1), api);
  const v = await viajeConPeajeSinAceptar(conductor(1), api, a, true);
  // Las dos esperan al conductor; aceptar llegó primero y pasa primero. La aprobación ya no puede
  // calcular el saldo antes de bloquear: lo calcula después, con el soporte aceptado.
  const soltar = await retener(`SELECT 1 FROM conductores WHERE id = ${v.conductorId} FOR NO KEY UPDATE`);
  let aceptando!: Promise<APIResponse>;
  let aprobando!: Promise<APIResponse>;
  try {
    aceptando = v.aceptar(b);
    await esperarDetenidas();
    aprobando = v.aprobar(a);
    await esperarDetenidas(2);
  } finally {
    await soltar();
  }
  expect((await aceptando).status()).toBe(200);
  expect((await aprobando).status()).toBe(200);
  await esperarSaldoCoherente(a, v.viajeId);
});

test('H36b · un soporte que se estaba aceptando no cambia un viaje ya aprobado', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const b = await sesionApi(new Guardias(), usuario('administrador', 1), api);
  const v = await viajeConPeajeSinAceptar(conductor(1), api, a);
  // Las dos revisaron que el viaje estaba en revisión; al soltar, la aprobación va primero.
  const soltar = await retener(`SELECT 1 FROM conductores WHERE id = ${v.conductorId} FOR UPDATE`);
  const aprobando = v.aprobar(a);
  let aceptando!: Promise<APIResponse>;
  try {
    await esperarDetenidas();
    aceptando = v.aceptar(b);
    await esperarDetenidas(2);
  } finally {
    await soltar();
  }
  await Promise.all([aprobando, aceptando]);
  await esperarSaldoCoherente(a, v.viajeId);
});

test('H37 · un soporte que entra mientras se aprueba se rechaza como tardío', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const c = conductor(1);
  const v = await viajeConPeajeSinAceptar(c, api, a);
  // Ciclos previos: el delta que sigue solo trae el soporte nuevo.
  await api.sincronizar();
  await api.sincronizar();
  const tardio = await c.subirSoporte({ viaje: v.item, tipo: 'ReciboInformal', valor: 40_000, categoria: 'OTROS', archivo: 'recibo_01.jpg', nombreVendedor: 'V', documentoVendedor: '1' });
  // Las dos esperan al conductor: la aprobación llegó primero; la ingesta revisa el viaje después.
  const soltar = await retener(`SELECT 1 FROM conductores WHERE id = ${v.conductorId} FOR NO KEY UPDATE`);
  let aprobando!: Promise<APIResponse>;
  let sincronizando!: Promise<unknown>;
  try {
    aprobando = v.aprobar(a);
    await esperarDetenidas();
    sincronizando = api.sincronizar();
    await esperarDetenidas(2);
  } finally {
    await soltar();
  }
  expect((await aprobando).status()).toBe(200);
  await sincronizando;
  await api.sincronizar();
  // Si la aprobación no pasó, el soporte entró a tiempo.
  const { estado } = await json(a, `/api/viajes/${v.viajeId}`);
  expect(estado === 'Aprobado' ? (await api.elemento('Soportes', tardio)).campos.EstadoSistema : 'Rechazado').toBe('Rechazado');
});

test('H38 · un soporte que choca con el panel al sincronizarse no se pierde', { tag: '@api' }, async ({ api, usuario, conductor }) => {
  const a = await sesionApi(new Guardias(), usuario('administrador'), api);
  const c = conductor(1);
  const { viajeItem, viajeId } = await viajeDeApp(c, api, a, { placa: 'EEA101' });
  await api.sincronizar();
  const nuevo = await c.subirSoporte({ viaje: viajeItem, tipo: 'ReciboInformal', valor: 40_000, categoria: 'OTROS', archivo: 'recibo_01.jpg', nombreVendedor: 'V', documentoVendedor: '1' });
  // Un interbloqueo forzado: la sincronización toma al conductor y espera el viaje, que otra transacción
  // tiene (KEY SHARE); esa transacción pide después al conductor. PostgreSQL cancela a la sincronización
  // (deadlock_timeout de 1 s frente a los 10 s de la otra).
  const conductorId = (await json(a, `/api/viajes/${viajeId}`)).conductorId as number;
  const soltar = await retener(`SELECT 1 FROM viajes WHERE id = ${viajeId} FOR KEY SHARE`);
  const sincronizando = api.sincronizar();
  await esperarDetenidas().finally(() => soltar(`SELECT 1 FROM conductores WHERE id = ${conductorId} FOR UPDATE`));
  await sincronizando;
  await api.sincronizar();
  await api.sincronizar();
  test.fail(marcarHallazgo, 'H38: un interbloqueo o un conflicto de versión al sincronizar se trata como error permanente: el delta avanza y el soporte no entra nunca.');
  expect((await api.elemento('Soportes', nuevo)).campos.EstadoSistema).toBe('Leido');
});
