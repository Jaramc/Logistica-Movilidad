import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import type { UsuarioActual } from '../auth/authApi';
import { ConductoresPage } from './ConductoresPage';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  servidor.resetHandlers();
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
});
afterAll(() => servidor.close());

const CONDUCTOR_SIN_MOVIMIENTOS = {
  id: 3, codigo: 'C03', nombreCompleto: 'CONDUCTOR PRUEBA', cedula: '••••1234', cuentaMicrosoft: null, cuentaVinculada: false, activo: true, creadoEn: '2026-01-01',
  saldo: 0, tieneMovimientos: false, partidasPendientes: [],
};

function montar(roles: UsuarioActual['roles'] = ['Administrador']) {
  return montarConSesion(<ConductoresPage />, roles);
}

describe('ConductoresPage: formulario de saldo inicial', () => {
  it('con dirección "La empresa le debe" envía el valor positivo', async () => {
    let cuerpoEnviado: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/conductores', () => HttpResponse.json([CONDUCTOR_SIN_MOVIMIENTOS])),
      http.post('/api/conductores/3/saldo-inicial', async ({ request }) => {
        cuerpoEnviado = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ id: 1, tipo: 'Inicial', valor: cuerpoEnviado.valor, saldoResultante: cuerpoEnviado.valor, fechaCorte: cuerpoEnviado.fechaCorte, justificacion: cuerpoEnviado.justificacion, viajeId: null, pagoSaldoId: null, creadoEn: '2026-01-01' }, { status: 201 });
      })
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Saldo inicial' }));

    const valorInput = await screen.findByLabelText('Valor');
    await user.clear(valorInput);
    await user.type(valorInput, '63500');
    // "EmpresaDebe" ya es la opción por defecto.
    await user.type(screen.getByLabelText(/^Justificación/), 'Saldo inicial de prueba');
    await user.click(screen.getByRole('button', { name: 'Guardar saldo inicial' }));

    await waitFor(() => expect(cuerpoEnviado).not.toBeNull());
    expect(cuerpoEnviado).toMatchObject({ valor: 63_500 });
  });

  it('con dirección "El conductor debe" envía el valor negativo', async () => {
    let cuerpoEnviado: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/conductores', () => HttpResponse.json([CONDUCTOR_SIN_MOVIMIENTOS])),
      http.post('/api/conductores/3/saldo-inicial', async ({ request }) => {
        cuerpoEnviado = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({}, { status: 201 });
      })
    );

    const user = userEvent.setup();
    montar();
    await user.click(await screen.findByRole('button', { name: 'Saldo inicial' }));

    const valorInput = await screen.findByLabelText('Valor');
    await user.clear(valorInput);
    await user.type(valorInput, '63500');
    await user.selectOptions(screen.getByTestId('direccion-saldo-inicial'), 'ConductorDebe');
    await user.type(screen.getByLabelText(/^Justificación/), 'Saldo inicial de prueba');
    await user.click(screen.getByRole('button', { name: 'Guardar saldo inicial' }));

    await waitFor(() => expect(cuerpoEnviado).not.toBeNull());
    expect(cuerpoEnviado).toMatchObject({ valor: -63_500 });
  });
});

describe('ConductoresPage: cuenta de Microsoft 365', () => {
  const ID_OBJETO = '0f8fad5b-d9cb-469f-a165-70867728950e';

  it('el Administrador vincula la cuenta con el id de objeto y el UPN', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/conductores', () => HttpResponse.json([CONDUCTOR_SIN_MOVIMIENTOS])),
      http.put('/api/conductores/3/cuenta-microsoft', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...CONDUCTOR_SIN_MOVIMIENTOS, cuentaMicrosoft: 'conductor1@ejemplo.com', cuentaVinculada: true });
      })
    );
    const user = userEvent.setup();
    montar();

    expect(await screen.findByTestId('cuenta-3')).toHaveTextContent('Sin vincular');
    await user.click(screen.getByRole('button', { name: 'Cuenta 365' }));
    const dialogo = screen.getByRole('form', { name: 'Cuenta de Microsoft 365' });
    const vincular = within(dialogo).getByRole('button', { name: 'Vincular cuenta' });

    await user.type(within(dialogo).getByLabelText(/Id de objeto/), 'no-es-un-guid');
    await user.type(within(dialogo).getByLabelText(/Cuenta \(UPN\)/), 'conductor1@ejemplo.com');
    expect(vincular).toBeDisabled(); // el id debe ser un GUID

    await user.clear(within(dialogo).getByLabelText(/Id de objeto/));
    await user.type(within(dialogo).getByLabelText(/Id de objeto/), ID_OBJETO);
    await user.click(vincular);

    await waitFor(() => expect(cuerpo).toEqual({ entraObjectId: ID_OBJETO, cuentaMicrosoft: 'conductor1@ejemplo.com' }));
  });

  it('muestra la cuenta enmascarada que llega del servidor y deja desvincular', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/conductores', () =>
        HttpResponse.json([{ ...CONDUCTOR_SIN_MOVIMIENTOS, cuentaMicrosoft: 'conductor1@ejemplo.com', cuentaVinculada: true }])),
      http.put('/api/conductores/3/cuenta-microsoft', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json(CONDUCTOR_SIN_MOVIMIENTOS);
      })
    );
    const confirmar = window.confirm;
    window.confirm = () => true;
    try {
      const user = userEvent.setup();
      montar();
      expect(await screen.findByTestId('cuenta-3')).toHaveTextContent('conductor1@ejemplo.com');
      await user.click(screen.getByRole('button', { name: 'Cuenta 365' }));
      await user.click(screen.getByRole('button', { name: 'Desvincular' }));
      await waitFor(() => expect(cuerpo).toEqual({ entraObjectId: null, cuentaMicrosoft: null }));
    } finally {
      window.confirm = confirmar;
    }
  });

  it('el Revisor no ve el botón de la cuenta', async () => {
    servidor.use(
      http.get('/api/conductores', () =>
        HttpResponse.json([{ ...CONDUCTOR_SIN_MOVIMIENTOS, cuentaMicrosoft: 'c•••••••••@ejemplo.com', cuentaVinculada: true }])));
    montar(['Revisor']);
    expect(await screen.findByTestId('cuenta-3')).toHaveTextContent('c•••••••••@ejemplo.com');
    expect(screen.queryByRole('button', { name: 'Cuenta 365' })).toBeNull();
  });
});
