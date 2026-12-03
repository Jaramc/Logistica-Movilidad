import { afterAll, afterEach, beforeAll, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { crearQueryClient } from '../../lib/queryClient';
import { servidor } from '../../test/servidorMsw';
import { SesionesDeUsuario } from './SesionesDeUsuario';
import type { SesionUsuario, Usuario } from './usuariosApi';

beforeAll(() => servidor.listen());
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const sesion = (id: string, esActual = false): SesionUsuario => ({
  id, esActual, creadaEn: '2026-01-01T10:00:00Z', ultimoUsoEn: '2026-01-01T10:05:00Z', ip: '192.0.2.x', agente: `Chrome ${id}`,
});

it('muestra las sesiones, cierra una y luego todas las demás; la propia no se puede cerrar aquí', async () => {
  let abiertas = [sesion('a', true), sesion('b'), sesion('c')];
  servidor.use(
    http.get('/api/usuarios/u1/sesiones', () => HttpResponse.json(abiertas)),
    http.post('/api/usuarios/u1/sesiones/:sesionId/cerrar', ({ params }) => {
      abiertas = abiertas.filter((s) => s.id !== params.sesionId);
      return new HttpResponse(null, { status: 204 });
    }),
    http.post('/api/usuarios/u1/sesiones/cerrar', () => {
      abiertas = abiertas.filter((s) => s.esActual);
      return new HttpResponse(null, { status: 204 });
    })
  );
  const confirmar = vi.spyOn(window, 'confirm').mockReturnValue(true);
  const user = userEvent.setup();
  render(
    <QueryClientProvider client={crearQueryClient()}>
      <SesionesDeUsuario usuario={{ id: 'u1', email: 'uno@ejemplo.test' } as Usuario} />
    </QueryClientProvider>
  );

  const botones = await screen.findAllByRole('button', { name: 'Cerrar esta sesión' });
  expect(botones).toHaveLength(3);
  expect(botones[0]).toBeDisabled();
  await user.click(botones[1]!);
  await waitFor(() => expect(screen.queryByText('Chrome b')).not.toBeInTheDocument());
  expect(screen.getByText('Chrome c')).toBeInTheDocument();

  await user.click(screen.getByRole('button', { name: 'Cerrar las demás' }));
  await waitFor(() => expect(screen.queryByText('Chrome c')).not.toBeInTheDocument());
  expect(screen.getByText('Chrome a')).toBeInTheDocument();
  confirmar.mockRestore();
});
