import { describe, it, expect, beforeAll, afterAll, afterEach, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { crearQueryClient } from '../../lib/queryClient';
import { servidor, problema } from '../../test/servidorMsw';
import { SesionContext, type EstadoSesion } from '../auth/sesionContext';
import { ViajesPage } from './ViajesPage';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  servidor.resetHandlers();
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
});
afterAll(() => servidor.close());

const SESION_ADMIN: EstadoSesion = {
  usuario: {
    id: '1', email: 'admin@empresa.co', nombreCompleto: 'Admin', roles: ['Administrador'],
    tiene2fa: true, sesionConMfa: true, debeCambiarPassword: false, equipoRecordado: false,
  },
  cargando: false,
  mensaje: null,
  refrescar: async () => {},
  entrar: () => {},
  cerrarSesion: async () => {},
};

function montar() {
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
  return render(
    <QueryClientProvider client={crearQueryClient()}>
      <SesionContext.Provider value={SESION_ADMIN}>
        <ViajesPage />
      </SesionContext.Provider>
    </QueryClientProvider>
  );
}

const VIAJE_BASE = {
  id: 1, conductorId: 5, conductorCodigo: 'C05', conductorNombre: 'MARIO PRUEBA', vehiculoId: 9, placa: 'FTW925',
  origen: 'Buenaventura', destino: 'Medellín', cliente: 'Cliente Ejemplo', manifiesto: null, flete: 6_976_800,
  fechaInicio: '2026-06-13', fechaFin: null, estado: 'Abierto', saldoViaje: null, pendiente: null,
  anticipoTraslados: 0, planillaId: null, traslados: [],
};

describe('ViajesPage: abrir un viaje', () => {
  it('envía conductorId, vehiculoId y los datos del formulario a POST /api/viajes', async () => {
    let cuerpoEnviado: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes', () => HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 20, totalPages: 0 })),
      http.get('/api/conductores', () => HttpResponse.json([{ id: 5, codigo: 'C05', nombreCompleto: 'MARIO PRUEBA', cedula: '••••1234', cuentaMicrosoft: null, cuentaVinculada: false, activo: true, creadoEn: '2026-01-01', saldo: 0, tieneMovimientos: false, partidasPendientes: [] }])),
      http.get('/api/vehiculos', () => HttpResponse.json([{ id: 9, placa: 'FTW925', tipo: 'Tractomula', categoriaPeaje: null, activo: true }])),
      http.post('/api/viajes', async ({ request }) => {
        cuerpoEnviado = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...VIAJE_BASE }, { status: 201 });
      })
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Abrir viaje' }));

    await user.selectOptions(await screen.findByLabelText('Conductor'), '5');
    await user.selectOptions(screen.getByLabelText('Vehículo'), '9');
    await user.type(screen.getByLabelText(/^Cliente/), 'Cliente Ejemplo');
    await user.type(screen.getByLabelText(/^Origen/), 'Buenaventura');
    await user.type(screen.getByLabelText(/^Destino/), 'Medellín');

    // Hay dos botones "Abrir viaje": el que abre el formulario y el de enviarlo (el último).
    const botones = screen.getAllByRole('button', { name: 'Abrir viaje' });
    await user.click(botones[botones.length - 1]!);

    await waitFor(() => expect(cuerpoEnviado).not.toBeNull());
    expect(cuerpoEnviado).toMatchObject({ conductorId: 5, vehiculoId: 9, cliente: 'Cliente Ejemplo', origen: 'Buenaventura', destino: 'Medellín' });
    // Por defecto se liquida con la planilla, como antes, y sin anticipo.
    expect(cuerpoEnviado).toMatchObject({ modoLiquidacion: 'Planilla', anticipo: null, medioAnticipo: null });
  });

  it('con soportes y anticipo, manda el modo, el anticipo y su medio', async () => {
    let cuerpoEnviado: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes', () => HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 20, totalPages: 0 })),
      http.get('/api/conductores', () => HttpResponse.json([{ id: 5, codigo: 'C05', nombreCompleto: 'MARIO PRUEBA', cedula: '••••1234', cuentaMicrosoft: null, cuentaVinculada: false, activo: true, creadoEn: '2026-01-01', saldo: 0, tieneMovimientos: false, partidasPendientes: [] }])),
      http.get('/api/vehiculos', () => HttpResponse.json([{ id: 9, placa: 'FTW925', tipo: 'Tractomula', categoriaPeaje: null, activo: true }])),
      http.post('/api/viajes', async ({ request }) => {
        cuerpoEnviado = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...VIAJE_BASE, canalCreacion: 'Panel', modoLiquidacion: 'Soportes' }, { status: 201 });
      })
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Abrir viaje' }));
    await user.selectOptions(await screen.findByLabelText('Conductor'), '5');
    await user.selectOptions(screen.getByLabelText('Vehículo'), '9');
    await user.type(screen.getByLabelText(/^Cliente/), 'Cliente Ejemplo');
    await user.type(screen.getByLabelText(/^Origen/), 'Medellín');
    await user.type(screen.getByLabelText(/^Destino/), 'Bogotá');
    await user.type(screen.getByLabelText(/Anticipo inicial/), '800000');
    await user.selectOptions(screen.getByLabelText('Medio del anticipo'), 'Efectivo');
    await user.click(screen.getByRole('radio', { name: /Con los soportes/ }));

    const botones = screen.getAllByRole('button', { name: 'Abrir viaje' });
    await user.click(botones[botones.length - 1]!);

    await waitFor(() => expect(cuerpoEnviado).not.toBeNull());
    expect(cuerpoEnviado).toMatchObject({ modoLiquidacion: 'Soportes', anticipo: 800_000, medioAnticipo: 'Efectivo' });
  });
});

describe('ViajesPage: registrar un traslado', () => {
  it('lo agrega al viaje abierto', async () => {
    let cuerpoTraslado: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes', () => HttpResponse.json({ items: [VIAJE_BASE], totalCount: 1, page: 1, pageSize: 20, totalPages: 1 })),
      http.get('/api/viajes/1', () => HttpResponse.json(VIAJE_BASE)),
      http.post('/api/viajes/1/traslados', async ({ request }) => {
        cuerpoTraslado = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ id: 1, fecha: cuerpoTraslado.fecha, valor: cuerpoTraslado.valor, medio: cuerpoTraslado.medio, nota: null, creadoEn: '2026-06-13T00:00:00Z' }, { status: 201 });
      })
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Ver' }));
    await user.click(await screen.findByRole('button', { name: 'Registrar traslado' }));

    const valorInput = screen.getByLabelText('Valor');
    await user.clear(valorInput);
    await user.type(valorInput, '2800000');
    await user.click(screen.getByRole('button', { name: 'Guardar traslado' }));

    await waitFor(() => expect(cuerpoTraslado).not.toBeNull());
    expect(cuerpoTraslado).toMatchObject({ valor: 2_800_000, medio: 'Transferencia' });
  });
});

describe('ViajesPage: aprobar sin planilla', () => {
  it('muestra el error 422 del servidor', async () => {
    servidor.use(
      http.get('/api/viajes', () => HttpResponse.json({ items: [VIAJE_BASE], totalCount: 1, page: 1, pageSize: 20, totalPages: 1 })),
      http.get('/api/viajes/1', () => HttpResponse.json(VIAJE_BASE)),
      http.post('/api/viajes/1/aprobar', () =>
        problema(422, 'El viaje debe tener una planilla guardada y al menos un traslado registrado para poder aprobarse.')
      )
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Ver' }));
    await user.click(await screen.findByRole('button', { name: 'Aprobar viaje' }));

    expect(await screen.findByText(/debe tener una planilla guardada/i)).toBeInTheDocument();
  });
});

describe('ViajesPage: viaje que llegó de la app', () => {
  const VIAJE_APP = { ...VIAJE_BASE, estado: 'EnRevision', planillaId: 77, desdeApp: true, planillaPendiente: true, anticipoDeclarado: 500_000 };
  const SOPORTES = {
    soportes: [],
    totalAceptado: 0,
    totalPlanilla: 45_000,
    fotosPlanilla: [{ id: 9, nombreArchivo: 'planilla.jpg', contentType: 'image/jpeg', tamanoBytes: 3, url: '/api/viajes/1/archivos/9', original: true }],
  };
  const BORRADOR = {
    id: 77, placa: 'FTW925', conductor: 'MARIO PRUEBA', origen: 'BOGOTA', destino: 'CALI', fechaInicial: '2026-06-13', fechaFinal: '2026-06-15',
    manifiesto: null, empresaTransportadora: null, flete: 1_000_000, anticipo: 2_800_000, totalGastos: 45_000, estadoRevision: 'Pendiente',
    gastos: [{ id: 1, concepto: 'Peaje Pescadero', conceptoCanonico: 'PEAJES', valor: 45_000, orden: 1, etiqueta: null, descripcion: 'Peaje Pescadero' }],
  };

  function handlersBase() {
    return [
      http.get('/api/viajes', () => HttpResponse.json({ items: [VIAJE_APP], totalCount: 1, page: 1, pageSize: 20, totalPages: 1 })),
      http.get('/api/viajes/1', () => HttpResponse.json(VIAJE_APP)),
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(SOPORTES)),
    ];
  }

  it('avisa en la planilla las fechas que hay que corregir antes de aprobar (H04)', async () => {
    const aviso = 'La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026). Corrígela antes de aprobar.';
    servidor.use(
      http.get('/api/viajes', () => HttpResponse.json({ items: [VIAJE_APP], totalCount: 1, page: 1, pageSize: 20, totalPages: 1 })),
      http.get('/api/viajes/1', () => HttpResponse.json({ ...VIAJE_APP, avisosPlanilla: [aviso] }))
    );
    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Ver' }));

    expect(await screen.findByText(aviso)).toBeInTheDocument();
    expect(screen.getByText('Revisa las fechas de la planilla')).toBeInTheDocument();
  });

  it('la pestaña Soportes carga los soportes del viaje', async () => {
    servidor.use(...handlersBase());
    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Ver' }));
    await user.click(await screen.findByRole('tab', { name: 'Soportes' }));
    expect(await screen.findByText('Este viaje todavía no tiene soportes.')).toBeInTheDocument();
    expect(screen.getByTestId('totales-soportes')).toHaveTextContent(/45\.000/);
  });

  it('avisa que la planilla no está revisada y la abre en el procesador para revisarla y guardarla', async () => {
    URL.createObjectURL = vi.fn(() => 'blob:planilla');
    URL.revokeObjectURL = vi.fn();
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      ...handlersBase(),
      http.get('/api/conductores/5', () => HttpResponse.json({ id: 5, codigo: 'C05', nombreCompleto: 'MARIO PRUEBA', cedula: '••••1234', cuentaMicrosoft: null, cuentaVinculada: false, activo: true, creadoEn: '2026-01-01', saldo: 0, tieneMovimientos: false, partidasPendientes: [] })),
      http.get('/api/planillas/77', () => HttpResponse.json(BORRADOR)),
      http.get('/api/viajes/1/archivos/9', () => new HttpResponse(new Uint8Array([0xff, 0xd8, 0xff]), { headers: { 'Content-Type': 'image/jpeg' } })),
      http.post('/api/planillas', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ mensaje: 'ok', id: 77, data: { placa: 'FTW925', totalGastos: 45_000, saldoViaje: 0, saldoAnterior: 0, saldoTotal: 0 } }, { status: 201 });
      })
    );
    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Ver' }));

    expect(await screen.findByText(/La planilla llegó de la app y nadie la ha revisado/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cargar planilla' })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Revisar planilla' }));

    expect(await screen.findByText('Borrador que llegó de la app')).toBeInTheDocument();
    // El origen está en la pestaña "Datos del viaje"; se verifica en lo que se envía al guardar.
    expect(await screen.findByDisplayValue('Peaje Pescadero')).toBeInTheDocument();
    await waitFor(() => expect(URL.createObjectURL).toHaveBeenCalled()); // la foto de la planilla en el visor

    await user.click(screen.getByRole('button', { name: /Aprobar y Guardar en BD/ }));
    await waitFor(() => expect(cuerpo).not.toBeNull());
    expect(cuerpo).toMatchObject({ viajeId: 1, origen: 'BOGOTA', destino: 'CALI', anticipo: 2_800_000 });
    expect((cuerpo as unknown as { gastos: unknown[] }).gastos).toHaveLength(1);
  });
});
