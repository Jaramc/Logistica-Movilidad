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
  conductor: Conductor, api: ApiE2E, lector: ClienteHttp, opciones: { placa: string; conPlanilla?: boolean },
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
 * Aprueba por la API un viaje de la app enviado a revisión: guarda la planilla tal como la leyó el
 * OCR (con las fechas dentro del viaje, por H04), registra un traslado, acepta los soportes leídos,
 * el Administrador acepta todas las alertas y aprueba (en rojo, con justificación, si hace falta).
 */
export async function aprobarViajeDeApp(admin: ClienteHttp, viajeId: number): Promise<void> {
  const viaje = await (await admin.get(`/api/viajes/${viajeId}`)).json();
  const borrador = await (await admin.get(`/api/Planillas/${viaje.planillaId}`)).json();
  const guardar = await admin.enviar('POST', '/api/Planillas', {
    viajeId, origen: borrador.origen, destino: borrador.destino, fechaInicial: '2026-11-01', fechaFinal: '2026-11-05',
    flete: borrador.flete, anticipo: borrador.anticipo, placa: viaje.placa,
    gastos: borrador.gastos.map((g: { concepto: string; valor: number; etiqueta: string | null; descripcion: string | null }) => ({
      concepto: g.concepto, valor: g.valor, etiqueta: g.etiqueta, descripcion: g.descripcion,
    })),
  });
  expect(guardar.status(), await guardar.text()).toBeLessThan(300);
  expect((await admin.enviar('POST', `/api/viajes/${viajeId}/traslados`, { fecha: '2026-11-02', valor: 100_000, medio: 'Transferencia', nota: null })).status()).toBe(201);

  const soportes = (await (await admin.get(`/api/viajes/${viajeId}/soportes`)).json()).soportes as { id: number; estado: string; version: number; valorLeido: number | null; valorConductor: number }[];
  for (const s of soportes.filter((x) => x.estado === 'Leido')) {
    const r = await admin.enviar('POST', `/api/soportes/${s.id}/aceptar`, s.valorLeido === null
      ? { valorAceptado: s.valorConductor, justificacion: 'Aceptado en la prueba', version: s.version }
      : { valorAceptado: null, justificacion: null, version: s.version });
    expect(r.status(), await r.text()).toBe(200);
  }

  const alertas = (await (await admin.get(`/api/viajes/${viajeId}/alertas`)).json()).alertas as { id: number; estado: string; version: number }[];
  for (const a of alertas.filter((x) => x.estado === 'Abierta')) {
    const r = await admin.enviar('POST', `/api/viajes/${viajeId}/alertas/${a.id}/decidir`, { decision: 'Aceptar', comentario: 'Revisado en la prueba', version: a.version });
    expect(r.status(), await r.text()).toBe(200);
  }

  const semaforo = (await (await admin.get(`/api/viajes/${viajeId}`)).json()).semaforo as string;
  const r = await admin.enviar('POST', `/api/viajes/${viajeId}/aprobar`, semaforo === 'Rojo' ? { justificacion: 'Aprobado en rojo en la prueba' } : {});
  expect(r.status(), await r.text()).toBe(200);
}
