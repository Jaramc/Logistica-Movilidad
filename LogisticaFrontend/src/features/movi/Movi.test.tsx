import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import { DURACION_TRANSFORMACION_MS, Movi } from './Movi';

const tarjeta = {
  id: '6f1c2a54-0b8e-4c55-9d8a-5a3e1f0c7b21',
  titulo: 'Crear viaje',
  detalle: ['Placa: ABC123', 'Flete: $ 2.500.000'],
  metodo: 'POST',
  ruta: '/api/viajes',
  cuerpo: { conductorId: 1, vehiculoId: 2, origen: 'Bogotá', destino: 'Cali', cliente: 'X', manifiesto: null, flete: 2500000, fechaInicio: '2026-12-18' },
  idempotente: false,
};

function menosMovimiento(activo: boolean) {
  vi.stubGlobal('matchMedia', (consulta: string) => ({
    matches: activo && consulta.includes('reduce'),
    media: consulta,
    addEventListener: () => {},
    removeEventListener: () => {},
  }));
}

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  servidor.resetHandlers();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});
afterAll(() => servidor.close());

const disponible = () => servidor.use(http.get('/api/movi/estado', () => HttpResponse.json({ disponible: true })));

describe('Movi', () => {
  it('se transforma en robot antes de abrir el chat y vuelve a camión al cerrar con Esc', async () => {
    menosMovimiento(false);
    disponible();
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    montarConSesion(<Movi />);

    const boton = screen.getByRole('button', { name: 'Abrir Movi, el asistente' });
    expect(boton).toHaveAttribute('data-fase', 'camion');
    await user.click(boton);
    expect(boton).toHaveAttribute('data-fase', 'transformando');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    act(() => vi.advanceTimersByTime(DURACION_TRANSFORMACION_MS));
    expect(screen.getByRole('dialog', { name: 'Movi' })).toBeInTheDocument();
    expect(boton).toHaveAttribute('data-fase', 'robot');

    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(boton).toHaveAttribute('data-fase', 'volviendo');
    act(() => vi.advanceTimersByTime(DURACION_TRANSFORMACION_MS));
    expect(boton).toHaveAttribute('data-fase', 'camion');
  });

  it('con movimiento reducido abre el chat sin animación', async () => {
    menosMovimiento(true);
    disponible();
    const user = userEvent.setup();
    montarConSesion(<Movi />);
    await user.click(screen.getByRole('button', { name: 'Abrir Movi, el asistente' }));
    expect(screen.getByRole('dialog', { name: 'Movi' })).toBeInTheDocument();
  });

  it('sin clave en el servidor dice que no está disponible y no deja escribir', async () => {
    menosMovimiento(true);
    const user = userEvent.setup();
    montarConSesion(<Movi />);
    await user.click(screen.getByRole('button', { name: 'Abrir Movi, el asistente' }));
    expect(await screen.findByText(/Movi no está disponible en este momento/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Mensaje para Movi')).not.toBeInTheDocument();
  });

  it('una acción solo se ejecuta al pulsar Confirmar, por el endpoint normal y marcada como de Movi', async () => {
    menosMovimiento(true);
    disponible();
    const creados: { cuerpo: unknown; marca: string | null }[] = [];
    servidor.use(
      http.post('/api/movi/mensajes', () => HttpResponse.json({ texto: 'Preparé la propuesta.', tarjetas: [tarjeta] })),
      http.post('/api/viajes', async ({ request }) => {
        creados.push({ cuerpo: await request.json(), marca: request.headers.get('X-Movi-Tarjeta') });
        return HttpResponse.json({ id: 77 }, { status: 201 });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<Movi />);
    await user.click(screen.getByRole('button', { name: 'Abrir Movi, el asistente' }));
    await user.type(await screen.findByLabelText('Mensaje para Movi'), 'Crea un viaje{Enter}');

    const propuesta = await screen.findByRole('article', { name: 'Propuesta: Crear viaje' });
    expect(propuesta).toHaveTextContent('Flete: $ 2.500.000');
    expect(creados).toHaveLength(0);

    await user.click(screen.getByRole('button', { name: 'Confirmar' }));
    await waitFor(() => expect(creados).toHaveLength(1));
    expect(creados[0]).toEqual({ cuerpo: tarjeta.cuerpo, marca: tarjeta.id });
    expect(await screen.findByText(/Viaje #77 creado/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirmar' })).not.toBeInTheDocument();
  });

  it('descartar una propuesta no llama a nada', async () => {
    menosMovimiento(true);
    disponible();
    servidor.use(http.post('/api/movi/mensajes', () => HttpResponse.json({ texto: 'Preparé la propuesta.', tarjetas: [tarjeta] })));
    const user = userEvent.setup();
    montarConSesion(<Movi />);
    await user.click(screen.getByRole('button', { name: 'Abrir Movi, el asistente' }));
    await user.type(await screen.findByLabelText('Mensaje para Movi'), 'Crea un viaje{Enter}');
    await user.click(await screen.findByRole('button', { name: 'Descartar' }));
    expect(screen.getByText('Descartado.')).toBeInTheDocument();
  });

  it('limita el mensaje a 1.000 caracteres', async () => {
    menosMovimiento(true);
    disponible();
    const user = userEvent.setup();
    montarConSesion(<Movi />);
    await user.click(screen.getByRole('button', { name: 'Abrir Movi, el asistente' }));
    expect(await screen.findByLabelText('Mensaje para Movi')).toHaveAttribute('maxLength', '1000');
  });
});
