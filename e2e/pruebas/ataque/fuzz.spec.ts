import { randomUUID } from 'node:crypto';
import { claveAlAzar } from '../../soporte/claves';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { casosDeCuerpo, problemaDeRespuesta, type Cuerpo } from '../../soporte/fuzz';
import { Guardias } from '../../soporte/guardias';
import { PERMISOS_ESPERADOS } from '../../permisos.esperados';

/**
 * Bloque 6: fuzz de cada POST, PUT y PATCH del OpenAPI. @api: no usa navegador.
 * Un cuerpo inválido siempre es 4xx; cualquier error es un ProblemDetails sin detalles internos; nunca 5xx.
 */

test.use({ semillaPorPrueba: true });

const gasto = { concepto: 'PEAJES', valor: 10_000, etiqueta: 'PEAJES', descripcion: null, categoria: 'PEAJES' };

/** Un cuerpo válido por endpoint. null = no recibe cuerpo (o recibe un archivo: Bloque 7). */
const CUERPOS: Record<string, Cuerpo | null> = {
  'POST /api/auth/login': { email: 'nadie@e2e.example', password: claveAlAzar() },
  'POST /api/auth/login-2fa': { codigo: '000000', recordarEquipo: true },
  'POST /api/auth/login-recuperacion': { codigo: 'ABCDE-FGHIJ' },
  'POST /api/auth/logout': null,
  'POST /api/auth/olvidar-equipo': null,
  'POST /api/auth/cambiar-password': { passwordActual: claveAlAzar(), passwordNueva: claveAlAzar() },
  'POST /api/auth/2fa/configurar': null,
  'POST /api/auth/2fa/verificar': { codigo: '000000' },
  'POST /api/auth/2fa/regenerar-codigos': { password: claveAlAzar() },
  // App del conductor: con la sesión del panel responden 401; el ingreso es anónimo.
  'POST /api/conductor/auth/ingresar': { cedula: '100200300', clave: claveAlAzar() },
  'POST /api/conductor/auth/cambiar-clave': { claveActual: claveAlAzar(), claveNueva: claveAlAzar() },
  'POST /api/conductor/auth/salir': null,
  'POST /api/conductor/auth/consentimiento': { version: '2026-12-borrador' },
  'POST /api/conductor/viajes': { placa: 'EEA101', origen: 'CALI', destino: 'PASTO', cliente: 'CLIENTE', flete: 1_000_000, anticipo: 0 },
  'POST /api/conductor/viajes/{id}/soportes': null,
  'POST /api/conductor/viajes/{id}/cerrar': { fechaFin: '2026-11-05' },
  'POST /api/conductor/reportes': { tipo: 'Otro', viajeId: 1, valor: 1_000, fecha: '2026-11-02', nota: 'n' },
  'POST /api/viajes': { conductorId: 1, vehiculoId: 1, origen: 'CALI', destino: 'PASTO', cliente: 'CLIENTE', manifiesto: 'M-1', flete: 1_000_000, fechaInicio: '2026-11-01' },
  'POST /api/viajes/{id}/traslados': { fecha: '2026-11-02', valor: 1_000, medio: 'Efectivo', nota: 'n' },
  'POST /api/viajes/{id}/aprobar': { justificacion: 'j' },
  'POST /api/viajes/{id}/reabrir': { motivo: 'm' },
  'POST /api/viajes/{id}/justificaciones': { categoria: 'PARQUEO', valor: 1, texto: 't' },
  'POST /api/viajes/{id}/justificaciones/{justificacionId}/anular': { motivo: 'm' },
  'POST /api/viajes/{id}/alertas/{alertaId}/decidir': { decision: 'Rechazar', comentario: 'c', version: 1 },
  'POST /api/soportes/{id}/aceptar': { valorAceptado: 1_000, justificacion: 'j', version: 1, categoria: 'ACPM' },
  'POST /api/soportes/{id}/rechazar': { motivo: 'm', version: 1 },
  'POST /api/viajes/{id}/liquidar-con-soportes': { motivo: 'm' },
  // Multipart con archivos: lo cubren archivos.spec.ts y las pruebas de integración.
  'POST /api/viajes/{viajeId}/soportes': null,
  'PUT /api/soportes/{id}/carga': { tipo: 'ReciboPOS', valorDeclarado: 1_000, canal: 'WhatsApp', nota: 'n', version: 1 },
  'POST /api/soportes/{id}/borrar': { motivo: 'm', version: 1 },
  'POST /api/Planillas/extraer': null,
  'POST /api/Planillas': {
    viajeId: 1, origen: 'CALI', destino: 'PASTO', fechaInicial: '2026-11-01', fechaFinal: '2026-11-05', flete: 1_000_000, anticipo: 0, gastos: [gasto],
    placa: 'EEA101', manifiesto: 'M-1', empresaTransportadora: 'EMPRESA', jsonOcrCrudo: '[]', totalGastosDeclarado: 10_000,
    saldoViajeDeclarado: 1, saldoAnteriorDeclarado: 1, saldoNuevoDeclarado: 1,
  },
  'POST /api/conductores': { nombreCompleto: 'CONDUCTOR FUZZ', cedula: '100200300' },
  'PUT /api/conductores/{id}': { nombreCompleto: 'CONDUCTOR FUZZ' },
  'PUT /api/conductores/{id}/cuenta-microsoft': { entraObjectId: '11111111-2222-4333-8444-555555555555', cuentaMicrosoft: 'fuzz@ejemplo.com' },
  'POST /api/conductores/{id}/desactivar': null,
  'POST /api/conductores/{id}/acceso': null,
  'DELETE /api/conductores/{id}/acceso': null,
  'POST /api/conductores/{id}/saldo-inicial': { valor: 1_000, fechaCorte: '2026-11-01', justificacion: 'j' },
  'POST /api/conductores/{id}/pagos': { viajeId: 1, tipo: 'PagoEmpresa', valor: 1_000, fecha: '2026-11-02', quincena: '2026-11-1', medio: 'Efectivo', nota: 'n' },
  'POST /api/conductores/{id}/ajustes': { valor: 1_000, justificacion: 'j' },
  'POST /api/vehiculos': { placa: 'FZZ100', tipo: 'Tractomula' },
  'POST /api/vehiculos/{id}/desactivar': null,
  'POST /api/reportes-conductores/{id}/responder': { respuesta: 'r', version: 1 },
  'POST /api/sharepoint/detenidos/{lista}/{itemId}/liberar': { comentario: 'c', version: 1 },
  'POST /api/usuarios': { email: 'fuzz@e2e.example', nombreCompleto: 'FUZZ', rol: 'Consulta' },
  'PUT /api/usuarios/{id}/rol': { rol: 'Consulta' },
  'PUT /api/usuarios/{id}/estado': { activo: true },
  'POST /api/usuarios/{id}/password-temporal': null,
  'POST /api/usuarios/{id}/reiniciar-2fa': null,
  'POST /api/usuarios/{id}/sesiones/cerrar': null,
  'PUT /api/usuarios/{id}/foto': null,
  'DELETE /api/usuarios/{id}/foto': null,
  'POST /api/usuarios/{id}/sesiones/{sesionId}/cerrar': null,
  'POST /api/movi/mensajes': { mensajes: [{ rol: 'usuario', texto: '¿Cómo va el viaje de la placa EEA101?' }] },
};

const DE_ESCRITURA = Object.keys(PERMISOS_ESPERADOS).filter((o) => /^(POST|PUT|PATCH|DELETE) /.test(o));

/** Con 0,001 responden 500: es H17 y tiene su prueba en entradas.spec.ts. */
const H17 = new Set(['POST /api/viajes/{id}/traslados', 'POST /api/viajes/{id}/justificaciones', 'POST /api/conductores/{id}/pagos']);

/** Manda todos los casos de una operación. Los 5xx no pasan por los guardias: se juntan en la lista. */
async function fuzzear(
  cliente: Awaited<ReturnType<typeof sesionApi>>, operacion: string, valido: Cuerpo, ruta: string, problemas: string[],
): Promise<number> {
  const metodo = operacion.split(' ')[0]!;
  const casos = casosDeCuerpo(valido).filter((c) => !(H17.has(operacion) && c.nombre === 'valor: 0.001'));
  for (const caso of casos) {
    const r = await cliente.enviar(metodo, ruta, Buffer.from(caso.cuerpo, 'utf8'), { 'Content-Type': caso.contentType ?? 'application/json' });
    const problema = await problemaDeRespuesta(r, caso.invalido);
    if (problema) problemas.push(`${operacion} · ${caso.nombre} → ${problema}`);
  }
  return casos.length;
}

test('hay un cuerpo de fuzz para cada endpoint de escritura', { tag: '@api' }, async () => {
  expect(DE_ESCRITURA.filter((o) => !(o in CUERPOS))).toEqual([]);
});

test('fuzz con ids que no existen: siempre 4xx con ProblemDetails, nunca 5xx', { tag: '@api' }, async ({ api, usuario }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const problemas: string[] = [];
  let llamadas = 0;
  for (const operacion of DE_ESCRITURA) {
    const valido = CUERPOS[operacion];
    if (!valido || !operacion.includes('{')) continue;
    const ruta = operacion.split(' ')[1]!.replace('{lista}', 'Viajes')
      .replace(/\{\w+\}/g, operacion.includes('/usuarios/') ? randomUUID() : '999999');
    llamadas += await fuzzear(admin, operacion, valido, ruta, problemas);
  }
  await admin.cerrar();
  expect(llamadas).toBeGreaterThan(500);
  expect(problemas).toEqual([]);
});

test('fuzz con datos reales: nunca 5xx ni detalles internos', { tag: '@api' }, async ({ api, usuario, conductor, semilla }) => {
  const admin = await sesionApi(new Guardias(), usuario('administrador'), api);
  const c = conductor(1);
  const { viajeId } = await viajeDeApp(c, api, admin, { placa: 'EEA101', conPlanilla: true });
  await c.crearReporte({ Tipo: 'Otro', Nota: 'reporte' });
  await api.sincronizar();
  const json = async (ruta: string) => (await admin.get(ruta)).json();
  const soporte = (await json(`/api/viajes/${viajeId}/soportes`)).soportes[0];
  const alerta = (await json(`/api/viajes/${viajeId}/alertas`)).alertas[0];
  const reportes = await json('/api/reportes-conductores');
  const reporte = (reportes.items ?? reportes)[0];
  const justificacion = await admin.enviar('POST', `/api/viajes/${viajeId}/justificaciones`, { categoria: 'PARQUEO', valor: 1_000, texto: 't' });
  expect(justificacion.status(), await justificacion.text()).toBeLessThan(300);
  const justificacionId = (await json(`/api/viajes/${viajeId}/conciliacion`)).justificaciones[0].id;
  const conductorId = semilla.conductores[0]!.id;
  const otroConductor = semilla.conductores[1]!.id;

  const reales: Record<string, [string, Cuerpo]> = {
    'POST /api/viajes': ['/api/viajes', { conductorId: otroConductor, vehiculoId: semilla.vehiculos[1]!.id }],
    'POST /api/viajes/{id}/traslados': [`/api/viajes/${viajeId}/traslados`, {}],
    'POST /api/viajes/{id}/justificaciones': [`/api/viajes/${viajeId}/justificaciones`, {}],
    'POST /api/viajes/{id}/justificaciones/{justificacionId}/anular': [`/api/viajes/${viajeId}/justificaciones/${justificacionId}/anular`, {}],
    'POST /api/viajes/{id}/alertas/{alertaId}/decidir': [`/api/viajes/${viajeId}/alertas/${alerta.id}/decidir`, { version: alerta.version }],
    'POST /api/viajes/{id}/aprobar': [`/api/viajes/${viajeId}/aprobar`, {}],
    'POST /api/viajes/{id}/reabrir': [`/api/viajes/${viajeId}/reabrir`, {}],
    'POST /api/soportes/{id}/aceptar': [`/api/soportes/${soporte.id}/aceptar`, { version: soporte.version }],
    'POST /api/soportes/{id}/rechazar': [`/api/soportes/${soporte.id}/rechazar`, { version: soporte.version }],
    'POST /api/Planillas': ['/api/Planillas', { viajeId }],
    'POST /api/conductores': ['/api/conductores', {}],
    'PUT /api/conductores/{id}': [`/api/conductores/${otroConductor}`, {}],
    'PUT /api/conductores/{id}/cuenta-microsoft': [`/api/conductores/${otroConductor}/cuenta-microsoft`, {}],
    'POST /api/conductores/{id}/saldo-inicial': [`/api/conductores/${otroConductor}/saldo-inicial`, {}],
    'POST /api/conductores/{id}/pagos': [`/api/conductores/${conductorId}/pagos`, { viajeId: null }],
    'POST /api/conductores/{id}/ajustes': [`/api/conductores/${conductorId}/ajustes`, {}],
    'POST /api/vehiculos': ['/api/vehiculos', {}],
    'POST /api/reportes-conductores/{id}/responder': [`/api/reportes-conductores/${reporte.id}/responder`, { version: reporte.version }],
    'POST /api/usuarios': ['/api/usuarios', {}],
    'POST /api/movi/mensajes': ['/api/movi/mensajes', {}],
  };
  const problemas: string[] = [];
  for (const [operacion, [ruta, datos]] of Object.entries(reales)) {
    await fuzzear(admin, operacion, { ...CUERPOS[operacion]!, ...datos }, ruta, problemas);
  }
  // Las lecturas siguen funcionando con lo que haya quedado guardado.
  for (const ruta of ['/api/viajes', `/api/viajes/${viajeId}`, `/api/viajes/${viajeId}/conciliacion`, `/api/viajes/${viajeId}/alertas`, '/api/Planillas',
    '/api/conductores', `/api/conductores/${conductorId}/movimientos`, '/api/vehiculos', '/api/usuarios', '/api/auditoria']) {
    const r = await admin.get(ruta);
    if (r.status() !== 200) problemas.push(`GET ${ruta} después del fuzz → ${r.status()}`);
  }
  await admin.cerrar();
  expect(problemas).toEqual([]);
});

test('fuzz de la autenticación: siempre 4xx con ProblemDetails, nunca 5xx', { tag: '@api' }, async ({ api, usuario }) => {
  const problemas: string[] = [];
  // Con sesión completa y sin ella. Cada operación usa un administrador distinto: varias claves malas bloquean la cuenta.
  const sinSesion = ['POST /api/auth/login', 'POST /api/auth/login-2fa', 'POST /api/auth/login-recuperacion'];
  const anonimo = await ClienteHttp.crear(new Guardias());
  for (const o of sinSesion) await fuzzear(anonimo, o, CUERPOS[o]!, o.split(' ')[1]!, problemas);
  await anonimo.cerrar();
  let i = 1;
  for (const o of ['POST /api/auth/cambiar-password', 'POST /api/auth/2fa/verificar', 'POST /api/auth/2fa/regenerar-codigos']) {
    const admin = await sesionApi(new Guardias(), usuario('administrador', i++), api);
    await fuzzear(admin, o, CUERPOS[o]!, o.split(' ')[1]!, problemas);
    await admin.cerrar();
  }
  expect(problemas).toEqual([]);
});
