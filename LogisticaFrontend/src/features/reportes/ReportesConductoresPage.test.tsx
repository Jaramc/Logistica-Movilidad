import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import { ReportesConductoresPage } from './ReportesConductoresPage';
import type { ReporteConductor } from './reportesApi';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  servidor.resetHandlers();
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
});
afterAll(() => servidor.close());

const REPORTE: ReporteConductor = {
  id: 4, conductorId: 1, conductorCodigo: 'C01', conductorNombre: 'CONDUCTOR UNO', viajeId: 7, tipo: 'TrasladoFaltante',
  valor: 100_000, fecha: '2026-11-05', nota: 'No me llegó', estado: 'Pendiente', respuesta: null, atendidoPor: null,
  atendidoEn: null, creadoEn: '2026-11-05T12:00:00Z', version: 55,
};

describe('ReportesConductoresPage', () => {
  it('lista los pendientes y al responder envía la respuesta con la versión', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    let estadoPedido: string | null = null;
    servidor.use(
      http.get('/api/reportes-conductores', ({ request }) => {
        estadoPedido = new URL(request.url).searchParams.get('estado');
        return HttpResponse.json(cuerpo ? [] : [REPORTE]);
      }),
      http.post('/api/reportes-conductores/4/responder', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...REPORTE, estado: 'Atendido', respuesta: cuerpo.respuesta });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<ReportesConductoresPage />, ['Revisor']);

    const tarjeta = await screen.findByTestId('reporte-4');
    expect(estadoPedido).toBe('Pendiente');
    expect(tarjeta).toHaveTextContent('C01 · CONDUCTOR UNO — Traslado faltante');
    expect(tarjeta).toHaveTextContent(/100\.000/);
    expect(tarjeta).toHaveTextContent('No me llegó');

    const responder = within(tarjeta).getByRole('button', { name: 'Responder y marcar atendido' });
    expect(responder).toBeDisabled();
    await user.type(within(tarjeta).getByLabelText('Respuesta para el conductor'), 'Se consignó el 03/11');
    await user.click(responder);

    await waitFor(() => expect(cuerpo).toEqual({ respuesta: 'Se consignó el 03/11', version: 55 }));
    expect(await screen.findByText('No hay reportes pendientes.')).toBeInTheDocument();
  });

  it('muestra los atendidos con su respuesta y quién respondió', async () => {
    servidor.use(
      http.get('/api/reportes-conductores', ({ request }) =>
        HttpResponse.json(
          new URL(request.url).searchParams.get('estado') === 'Atendido'
            ? [{ ...REPORTE, estado: 'Atendido', respuesta: 'Listo', atendidoPor: 'Ana Gómez' }]
            : []
        ))
    );
    const user = userEvent.setup();
    montarConSesion(<ReportesConductoresPage />);

    await user.selectOptions(await screen.findByLabelText('Mostrar'), 'Atendido');
    expect(await screen.findByTestId('reporte-4')).toHaveTextContent('Respondido por Ana Gómez: Listo');
  });

  it('el rol Consulta ve los reportes pero no puede responder', async () => {
    servidor.use(http.get('/api/reportes-conductores', () => HttpResponse.json([REPORTE])));
    montarConSesion(<ReportesConductoresPage />, ['Consulta']);
    await screen.findByTestId('reporte-4');
    expect(screen.queryByRole('button', { name: 'Responder y marcar atendido' })).toBeNull();
  });
});
