import { expect } from '@playwright/test';
import type { ApiE2E, UsuarioSembrado } from './apiE2E';
import { ClienteHttp } from './clienteHttp';
import type { Conductor } from './conductor';
import type { Guardias } from './guardias';
import { codigoTotp } from './totp';

/** Sesión completa por la API (contraseña y TOTP). */
export async function sesionApi(guardias: Guardias, usuario: UsuarioSembrado, api: ApiE2E): Promise<ClienteHttp> {
  const cliente = await ClienteHttp.crear(guardias);
  const r1 = await cliente.login(usuario.email, usuario.password);
  expect(r1.status(), await r1.text()).toBe(200);
  const r2 = await cliente.login2fa(await codigoTotp(usuario.claveTotp, api));
  expect(r2.status(), await r2.text()).toBe(200);
  return cliente;
}

/** La sesión que prepara el escenario: ClienteHttp o ApiPanel (la de una página). */
export type SesionDeApi = Pick<ClienteHttp, 'get' | 'enviar'>;

export interface ViajeDeApp {
  viajeItem: number;
  viajeId: number;
  soporteItem: number;
}

/**
 * Un viaje abierto desde la app con una factura leída; con planilla, además enviado a revisión
 * con la foto de la planilla (borrador del OCR). La planilla del fixture declara mucho más que la
 * factura: deja alertas A01 rojas.
 */
export async function viajeDeApp(
  conductor: Conductor, api: ApiE2E, lector: SesionDeApi, opciones: { placa: string; conPlanilla?: boolean },
): Promise<ViajeDeApp> {
  await conductor.crearPerfil();
  const viajeItem = await conductor.abrirViaje({ placa: opciones.placa, flete: 3_000_000 });
  const soporteItem = await conductor.subirSoporte({ viaje: viajeItem, tipo: 'FacturaElectronica', valor: 120_000, categoria: 'ACPM', archivo: 'factura_qr_01.jpg' });
  await api.sincronizar();
  if (opciones.conPlanilla) {
    await conductor.enviarARevision(viajeItem);
    await api.sincronizar();
  }
  const bandeja = await (await lector.get(`/api/viajes?pagina=1&tamano=20&placa=${opciones.placa}`)).json();
  const viajeId = bandeja.items[0].id as number;
  return { viajeItem, viajeId, soporteItem };
}

/**
 * Deja un viaje de la app enviado a revisión listo para aprobar: guarda la planilla tal como la leyó
 * el OCR (con las fechas dentro del viaje, por H04), registra un traslado, acepta los soportes leídos
 * y decide todas las alertas. Las rojas se aceptan (solo un Administrador) o se rechazan.
 */
export async function prepararViajeDeApp(cliente: SesionDeApi, viajeId: number, rojas: 'Aceptar' | 'Rechazar'): Promise<void> {
  const viaje = await (await cliente.get(`/api/viajes/${viajeId}`)).json();
  const borrador = await (await cliente.get(`/api/Planillas/${viaje.planillaId}`)).json();
  const guardar = await cliente.enviar('POST', '/api/Planillas', {
    viajeId, origen: borrador.origen, destino: borrador.destino, fechaInicial: '2026-11-01', fechaFinal: '2026-11-05',
    flete: borrador.flete, anticipo: borrador.anticipo, placa: viaje.placa,
    gastos: borrador.gastos.map((g: { concepto: string; valor: number; etiqueta: string | null; descripcion: string | null }) => ({
      concepto: g.concepto, valor: g.valor, etiqueta: g.etiqueta, descripcion: g.descripcion,
    })),
  });
  expect(guardar.status(), await guardar.text()).toBeLessThan(300);
  expect((await cliente.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 100_000, medio: 'Transferencia', nota: null })).status()).toBe(201);

  const soportes = (await (await cliente.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes as { id: number; estado: string; version: number; valorLeido: number | null; valorConductor: number }[];
  for (const s of soportes.filter((x) => x.estado === 'Leido')) {
    const r = await cliente.enviar('POST', `/api/soportes/${s.id}/aceptar`, s.valorLeido === null
      ? { valorAceptado: s.valorConductor, justificacion: 'Aceptado en la prueba', version: s.version }
      : { valorAceptado: null, justificacion: null, version: s.version });
    expect(r.status(), await r.text()).toBe(200);
  }
  const alertas = (await (await cliente.get(`/api/viajes/${viajeId}/alertas`)).json()).alertas as { id: number; nivel: string; estado: string; version: number }[];
  for (const a of alertas.filter((x) => x.estado === 'Abierta')) {
    const decision = a.nivel === 'Roja' ? rojas : 'Aceptar';
    const r = await cliente.enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision, comentario: 'Revisado en la prueba', version: a.version });
    expect(r.status(), await r.text()).toBe(200);
  }
}

/** Aprueba un viaje ya preparado (en rojo, con justificación, si hace falta). */
export async function aprobarViaje(admin: SesionDeApi, viajeId: number): Promise<void> {
  const semaforo = (await (await admin.get(`/api/viajes/${viajeId}`)).json()).semaforo as string;
  const r = await admin.enviar('POST', `/api/viajes/${viajeId}/aprobar`, semaforo === 'Rojo' ? { justificacion: 'Aprobado en rojo en la prueba' } : {});
  expect(r.status(), await r.text()).toBe(200);
}
