import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import type { UsuarioActual } from '../auth/authApi';
import { ViajesPage } from './ViajesPage';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

type Roles = UsuarioActual['roles'];

const RESUMEN = {
  id: 7, conductorId: 5, conductorCodigo: 'C01', conductorNombre: 'CONDUCTOR UNO', vehiculoId: 9, placa: 'JYP108',
  origen: 'BOGOTA', destino: 'MEDELLIN', cliente: 'CLIENTE EJEMPLO', flete: 6_976_800, fechaInicio: '2026-06-13', fechaFin: null,
  estado: 'EnRevision', saldoViaje: null, aprobadoEn: null, semaforo: 'Rojo', alertasAbiertas: 2,
};

const DETALLE = {
  ...RESUMEN, manifiesto: null, pendiente: null, anticipoTraslados: 2_800_000, planillaId: 3, traslados: [],
  desdeApp: true, planillaPendiente: false, modoLiquidacion: 'Soportes', justificacionAprobacion: null, expedientePendiente: false, expedientes: 0,
};

const ALERTAS = {
  viajeId: 7, semaforo: 'Rojo', alertasAbiertas: 2,
  alertas: [
    { id: 1, viajeId: 7, soporteId: 21, codigo: 'A04', clave: 'A04:soporte:21', nivel: 'Roja', detalle: 'Soporte #21: mismo CUFE que el soporte #3 (viaje #2).', estado: 'Abierta', decididaPor: null, decididaPorNombre: null, decididaEn: null, comentario: null, creadaEn: '2026-06-20T10:00:00Z', actualizadaEn: '2026-06-20T10:00:00Z', version: 11 },
    { id: 2, viajeId: 7, soporteId: null, codigo: 'A01', clave: 'A01:PARQUEO', nivel: 'Amarilla', detalle: 'PARQUEO: faltan $50.000.', estado: 'Abierta', decididaPor: null, decididaPorNombre: null, decididaEn: null, comentario: null, creadaEn: '2026-06-20T10:00:00Z', actualizadaEn: '2026-06-20T10:00:00Z', version: 12 },
    { id: 3, viajeId: 7, soporteId: null, codigo: 'A03', clave: 'A03', nivel: 'Roja', detalle: 'Saldo nuevo distinto.', estado: 'Resuelta', decididaPor: 'u1', decididaPorNombre: 'Ana Gómez', decididaEn: '2026-06-20T11:00:00Z', comentario: 'Revisado.', creadaEn: '2026-06-20T10:00:00Z', actualizadaEn: '2026-06-20T12:00:00Z', version: 13 },
  ],
};

const CONCILIACION = {
  viajeId: 7, modoLiquidacion: 'Soportes',
  categorias: [
    { categoria: 'PEAJES', declarado: 400_000, soportado: 400_000, porRegla: 0, diferencia: 0, justificado: 0, porJustificar: 0 },
    { categoria: 'PORCENTAJE', declarado: 697_600, soportado: 0, porRegla: 697_600, diferencia: 0, justificado: 0, porJustificar: 0 },
    { categoria: 'PARQUEO', declarado: 271_600, soportado: 221_600, porRegla: 0, diferencia: 50_000, justificado: 0, porJustificar: 50_000 },
  ],
  totalDeclarado: 2_869_200, totalSoportado: 2_121_600, porcentaje: 697_600, totalJustificado: 0, calculado: 2_819_200,
  totalTraslados: 2_800_000, saldoViajeCalculado: 19_200, totalGastosEscrito: 2_869_200, saldoNuevoDeclarado: 69_200, justificaciones: [],
};

const SOPORTES = {
  soportes: [{ id: 21, archivos: [{ id: 5, nombreArchivo: 'foto.jpg', contentType: 'image/jpeg', tamanoBytes: 10, url: '/api/soportes/21/archivos/5', original: true }] }],
  totalAceptado: 0, totalPlanilla: 2_869_200, fotosPlanilla: [],
};

/** Monta la bandeja con un viaje y, si se pide, abre su detalle. */
async function montar(roles: Roles, detalle: Record<string, unknown> = DETALLE, abrir = true) {
  servidor.use(
    http.get('/api/viajes', () => HttpResponse.json({ items: [RESUMEN], totalCount: 1, page: 1, pageSize: 20, totalPages: 1 })),
    http.get('/api/viajes/7', () => HttpResponse.json(detalle)),
    http.get('/api/viajes/7/alertas', () => HttpResponse.json(ALERTAS)),
    http.get('/api/viajes/7/conciliacion', () => HttpResponse.json(CONCILIACION)),
    http.get('/api/viajes/7/soportes', () => HttpResponse.json(SOPORTES))
  );
  const user = userEvent.setup();
  montarConSesion(<ViajesPage />, roles);
  if (abrir) await user.click(await screen.findByRole('button', { name: 'Ver' }));
  return user;
}

describe('Bandeja de viajes con semáforo', () => {
  it('muestra el semáforo con texto (no solo color) y las alertas abiertas', async () => {
    await montar(['Consulta'], DETALLE, false);
    const semaforo = await screen.findByLabelText('Semáforo: Rojo');
    expect(semaforo).toHaveTextContent('Rojo');
    const fila = semaforo.closest('tr')!;
    expect(within(fila).getByText('2')).toBeInTheDocument();
  });

  it('filtra por semáforo, estado, conductor, placa y fechas', async () => {
    const pedidos: URLSearchParams[] = [];
    servidor.use(
      http.get('/api/viajes', ({ request }) => {
        pedidos.push(new URL(request.url).searchParams);
        return HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 20, totalPages: 0 });
      }),
      http.get('/api/conductores', () => HttpResponse.json([{ id: 5, codigo: 'C01', nombreCompleto: 'CONDUCTOR UNO' }]))
    );
    const user = userEvent.setup();
    montarConSesion(<ViajesPage />, ['Consulta']);

    await user.selectOptions(await screen.findByLabelText('Filtrar por semáforo'), 'Rojo');
    await user.selectOptions(screen.getByLabelText('Filtrar por estado'), 'EnRevision');
    await user.selectOptions(await screen.findByLabelText('Filtrar por conductor'), '5');
    await user.type(screen.getByLabelText('Filtrar por placa'), 'jyp108');
    await user.type(screen.getByLabelText('Filtrar desde la fecha'), '2026-06-01');
    await user.type(screen.getByLabelText('Filtrar hasta la fecha'), '2026-06-30');

    await waitFor(() => {
      const ultimo = pedidos[pedidos.length - 1]!;
      expect(ultimo.get('semaforo')).toBe('Rojo');
      expect(ultimo.get('estado')).toBe('EnRevision');
      expect(ultimo.get('conductorId')).toBe('5');
      expect(ultimo.get('placa')).toBe('JYP108');
      expect(ultimo.get('desde')).toBe('2026-06-01');
      expect(ultimo.get('hasta')).toBe('2026-06-30');
    });
  });
});

describe('Detalle: pestaña Conciliación', () => {
  it('muestra la tabla y los totales, y justifica sin soporte en la categoría con diferencia', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.post('/api/viajes/7/justificaciones', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...CONCILIACION }, { status: 201 });
      })
    );
    const user = await montar(['Revisor']);
    await user.click(screen.getByRole('tab', { name: 'Conciliación' }));

    const parqueo = await screen.findByRole('row', { name: 'Categoría PARQUEO' });
    expect(within(parqueo).getByText('$ 271.600')).toBeInTheDocument();
    expect(screen.getByText('por regla $ 697.600')).toBeInTheDocument();
    expect(screen.getByText('$ 19.200 a favor del conductor')).toBeInTheDocument();
    // Solo la categoría con diferencia ofrece justificar.
    expect(screen.getAllByRole('button', { name: 'Justificar sin soporte' })).toHaveLength(1);

    await user.click(within(parqueo).getByRole('button', { name: 'Justificar sin soporte' }));
    const formulario = screen.getByRole('region', { name: 'Justificar PARQUEO' });
    await user.type(within(formulario).getByLabelText(/^Justificación/), 'Parqueadero sin factura.');
    await user.click(within(formulario).getByRole('button', { name: 'Guardar justificación' }));

    await waitFor(() => expect(cuerpo).toEqual({ categoria: 'PARQUEO', valor: 50_000, texto: 'Parqueadero sin factura.' }));
  });

  it('el rol Consulta no puede justificar', async () => {
    const user = await montar(['Consulta']);
    await user.click(screen.getByRole('tab', { name: 'Conciliación' }));
    await screen.findByRole('row', { name: 'Categoría PARQUEO' });
    expect(screen.queryByRole('button', { name: 'Justificar sin soporte' })).not.toBeInTheDocument();
  });
});

describe('Detalle: pestaña Alertas', () => {
  it('lista nivel, detalle, foto del soporte, estado y la decisión de las resueltas', async () => {
    const user = await montar(['Administrador']);
    await user.click(screen.getByRole('tab', { name: /^Alertas/ }));

    const a04 = await screen.findByRole('listitem', { name: 'Alerta A04' });
    expect(within(a04).getByText('Roja')).toBeInTheDocument();
    expect(within(a04).getByText('Soporte duplicado')).toBeInTheDocument();
    expect(within(a04).getByRole('link', { name: 'Ver la foto del soporte #21' })).toHaveAttribute('href', '/api/soportes/21/archivos/5');
    const a03 = screen.getByRole('listitem', { name: 'Alerta A03' });
    expect(within(a03).getByText('Resuelta')).toBeInTheDocument();
    expect(within(a03).getByText(/Ana Gómez/)).toBeInTheDocument();
    expect(within(a03).queryByRole('button')).not.toBeInTheDocument();
  });

  it('el Administrador acepta una roja con comentario y la versión que leyó', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.post('/api/viajes/7/alertas/1/decidir', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json(ALERTAS);
      })
    );
    const user = await montar(['Administrador']);
    await user.click(screen.getByRole('tab', { name: /^Alertas/ }));
    const a04 = await screen.findByRole('listitem', { name: 'Alerta A04' });

    await user.click(within(a04).getByRole('button', { name: 'Aceptar' }));
    const confirmar = within(a04).getByRole('button', { name: 'Confirmar: aceptar' });
    expect(confirmar).toBeDisabled(); // el comentario es obligatorio
    await user.type(within(a04).getByLabelText(/^Comentario/), 'Revisado con el proveedor.');
    await user.click(confirmar);

    await waitFor(() => expect(cuerpo).toEqual({ decision: 'Aceptar', comentario: 'Revisado con el proveedor.', version: 11 }));
  });

  it('el Revisor no ve "Aceptar" en una roja, pero sí en una amarilla, y puede rechazar', async () => {
    const user = await montar(['Revisor']);
    await user.click(screen.getByRole('tab', { name: /^Alertas/ }));
    const a04 = await screen.findByRole('listitem', { name: 'Alerta A04' });
    expect(within(a04).queryByRole('button', { name: 'Aceptar' })).not.toBeInTheDocument();
    expect(within(a04).getByRole('button', { name: 'Rechazar' })).toBeInTheDocument();
    expect(within(a04).getByText('Una alerta roja solo la acepta un Administrador.')).toBeInTheDocument();
    const a01 = screen.getByRole('listitem', { name: 'Alerta A01' });
    expect(within(a01).getByRole('button', { name: 'Aceptar' })).toBeInTheDocument();
  });

  it('el rol Consulta solo lee', async () => {
    const user = await montar(['Consulta']);
    await user.click(screen.getByRole('tab', { name: /^Alertas/ }));
    await screen.findByRole('listitem', { name: 'Alerta A04' });
    expect(screen.queryByRole('button', { name: 'Aceptar' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rechazar' })).not.toBeInTheDocument();
  });
});

describe('Detalle: aprobar', () => {
  it('con alertas abiertas el botón explica cuántas faltan', async () => {
    await montar(['Administrador']);
    expect(await screen.findByText(/Faltan 2 alertas por decidir/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Aprobar viaje' })).toBeDisabled();
  });

  it('en rojo, el Revisor no puede aprobar', async () => {
    await montar(['Revisor'], { ...DETALLE, alertasAbiertas: 0 });
    expect(await screen.findByText('El viaje está en rojo: solo un Administrador puede aprobarlo.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Aprobar viaje' })).toBeDisabled();
  });

  it('en rojo, el Administrador aprueba con justificación', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.post('/api/viajes/7/aprobar', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ viaje: { ...DETALLE, estado: 'Aprobado', alertasAbiertas: 0 }, advertencias: null });
      })
    );
    const user = await montar(['Administrador'], { ...DETALLE, alertasAbiertas: 0 });
    await user.click(await screen.findByRole('button', { name: 'Aprobar en rojo…' }));
    const region = screen.getByRole('region', { name: 'Aprobar en rojo' });
    const boton = within(region).getByRole('button', { name: 'Aprobar en rojo' });
    expect(boton).toBeDisabled();
    await user.type(within(region).getByLabelText(/^Justificación/), 'Diferencias conocidas.');
    await user.click(boton);
    await waitFor(() => expect(cuerpo).toEqual({ justificacion: 'Diferencias conocidas.' }));
  });

  it('en verde y sin alertas abiertas, aprueba sin cuerpo', async () => {
    let llamado = false;
    servidor.use(
      http.post('/api/viajes/7/aprobar', () => {
        llamado = true;
        return HttpResponse.json({ viaje: { ...DETALLE, estado: 'Aprobado' }, advertencias: null });
      })
    );
    const user = await montar(['Revisor'], { ...DETALLE, semaforo: 'Verde', alertasAbiertas: 0 });
    await user.click(await screen.findByRole('button', { name: 'Aprobar viaje' }));
    await waitFor(() => expect(llamado).toBe(true));
  });
});

describe('Detalle: expediente', () => {
  const APROBADO = { ...DETALLE, estado: 'Aprobado', semaforo: 'Rojo', alertasAbiertas: 0, expedientes: 1, justificacionAprobacion: 'Diferencias conocidas.' };

  it('descarga PDF y JSON y verifica el hash', async () => {
    servidor.use(
      http.get('/api/viajes/7/expediente/verificar', () =>
        HttpResponse.json({ viajeId: 7, numero: 1, sha256Guardado: 'a'.repeat(64), sha256Calculado: 'a'.repeat(64), coincide: true, sha256PdfGuardado: 'b'.repeat(64), sha256PdfCalculado: 'b'.repeat(64), pdfCoincide: true, generadoEn: '2026-06-21T13:30:00Z' })
      )
    );
    const user = await montar(['Consulta'], APROBADO);
    const seccion = await screen.findByRole('region', { name: 'Expediente del viaje' });
    expect(within(seccion).getByRole('link', { name: /Descargar PDF/ })).toHaveAttribute('href', '/api/viajes/7/expediente.pdf');
    expect(within(seccion).getByRole('link', { name: /Descargar JSON/ })).toHaveAttribute('href', '/api/viajes/7/expediente.json');
    expect(screen.getByText('Diferencias conocidas.')).toBeInTheDocument();

    await user.click(within(seccion).getByRole('button', { name: /Verificar/ }));
    expect(await within(seccion).findByText('El expediente verifica')).toBeInTheDocument();
  });

  it('avisa si el expediente no verifica', async () => {
    servidor.use(
      http.get('/api/viajes/7/expediente/verificar', () =>
        HttpResponse.json({ viajeId: 7, numero: 1, sha256Guardado: 'a'.repeat(64), sha256Calculado: 'c'.repeat(64), coincide: false, sha256PdfGuardado: 'b'.repeat(64), sha256PdfCalculado: 'b'.repeat(64), pdfCoincide: true, generadoEn: '2026-06-21T13:30:00Z' })
      )
    );
    const user = await montar(['Administrador'], APROBADO);
    const seccion = await screen.findByRole('region', { name: 'Expediente del viaje' });
    await user.click(within(seccion).getByRole('button', { name: /Verificar/ }));
    expect(await within(seccion).findByText('El expediente NO verifica')).toBeInTheDocument();
    expect(within(seccion).getByText(/fue modificado/)).toBeInTheDocument();
  });

  it('muestra cuando el expediente está pendiente', async () => {
    await montar(['Administrador'], { ...APROBADO, expedientes: 0, expedientePendiente: true });
    expect(await screen.findByText('Expediente pendiente')).toBeInTheDocument();
  });
});

describe('Viaje en modo Planilla', () => {
  it('no muestra semáforo ni pestaña de alertas, y aprueba como siempre', async () => {
    await montar(['Revisor'], { ...DETALLE, modoLiquidacion: 'Planilla', semaforo: 'Verde', alertasAbiertas: 0 });
    expect(await screen.findByRole('tab', { name: 'Conciliación' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: /^Alertas/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Aprobar viaje' })).toBeEnabled();
  });
});
