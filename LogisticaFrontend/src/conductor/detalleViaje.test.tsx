import { render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest';
import { servidor } from '../test/servidorMsw';
import { DetalleViaje } from './pantallas/Viajes';
import type { Soporte, ViajeDetalle } from './api/conductorApi';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const soporte = (id: number, canal: Soporte['canal']): Soporte => ({
  id, tipo: 'TiquetePeaje', categoria: 'Peajes', valorDeclarado: 18_700, valorAceptado: null, estado: 'EnRevision',
  motivo: null, proveedor: null, recibidoEn: '2026-12-20T15:00:00Z', canal,
});

const VIAJE: ViajeDetalle = {
  id: 7, placa: 'EEA101', origen: 'MEDELLIN', destino: 'BOGOTA', cliente: 'CLIENTE INVENTADO', fechaInicio: '2026-12-20',
  fechaFin: null, estado: 'Abierto', flete: 2_500_000, anticipo: null, abiertoPorLaOficina: true, manifiesto: null,
  mensaje: '', traslados: [], soportes: [soporte(1, 'App'), soporte(2, 'Oficina')], puedeAgregarSoportes: true,
  puedeCerrar: false, tieneLiquidacion: false,
};

describe('detalle del viaje en la app del conductor', () => {
  it('dice cuáles gastos cargó la oficina', async () => {
    servidor.use(http.get('/api/conductor/viajes/7', () => HttpResponse.json(VIAJE)));
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <DetalleViaje id={7} />
      </QueryClientProvider>,
    );
    expect(await screen.findByText(/^Lo cargó la oficina el /)).toBeInTheDocument();
    expect(screen.getAllByText(/^Enviado el /)).toHaveLength(1);
  });
});
