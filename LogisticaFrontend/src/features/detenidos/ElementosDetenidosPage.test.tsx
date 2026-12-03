import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { problema, servidor, usuarioDePrueba } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import { PuertaDeAcceso } from '../auth/components/PuertaDeAcceso';
import { vistasPermitidas } from '../auth/permisos';
import type { ElementoDetenido } from './detenidosApi';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const DETENIDO: ElementoDetenido = {
  lista: 'Viajes', itemId: 12, duenoId: 'aaaaaaaa-0000-0000-0000-000000000001', dueno: 'C01 · CONDUCTOR UNO',
  detenidoEn: '2026-12-02T12:00:00Z', version: 77,
  ediciones: [
    { version: '3.0', editorId: 'bbbbbbbb-0000-0000-0000-000000000002', editor: 'C02 · CONDUCTOR DOS', editadoEn: '2026-12-02T11:00:00Z' },
    { version: '4.0', editorId: 'cccccccc-0000-0000-0000-000000000003', editor: null, editadoEn: null },
  ],
};

async function abrirVista() {
  const user = userEvent.setup();
  montarConSesion(<PuertaDeAcceso />);
  await user.click(screen.getByRole('button', { name: 'Elementos detenidos' }));
  return user;
}

describe('ElementosDetenidosPage', () => {
  it('solo la ve el Administrador', () => {
    expect(vistasPermitidas(usuarioDePrueba({ roles: ['Administrador'] }))).toContain('detenidos');
    expect(vistasPermitidas(usuarioDePrueba({ roles: ['Revisor'] }))).not.toContain('detenidos');
    expect(vistasPermitidas(usuarioDePrueba({ roles: ['Consulta'] }))).not.toContain('detenidos');
  });

  it('lista dueño y quién editó, y libera con comentario y versión', async () => {
    let cuerpo: unknown = null;
    servidor.use(
      http.get('/api/sharepoint/detenidos', () => HttpResponse.json(cuerpo ? [] : [DETENIDO])),
      http.post('/api/sharepoint/detenidos/Viajes/12/liberar', async ({ request }) => {
        cuerpo = await request.json();
        return new HttpResponse(null, { status: 204 });
      })
    );
    const user = await abrirVista();

    const fila = await screen.findByTestId('detenido-Viajes-12');
    expect(fila).toHaveTextContent('C01 · CONDUCTOR UNO');
    expect(fila).toHaveTextContent('C02 · CONDUCTOR DOS');
    expect(fila).toHaveTextContent('Cuenta sin vincular (cccccccc-0000-0000-0000-000000000003) · sin fecha');

    await user.click(within(fila).getByRole('button', { name: 'Liberar' }));
    const confirmar = screen.getByRole('button', { name: 'Confirmar liberación' });
    expect(confirmar).toBeDisabled();
    await user.type(screen.getByLabelText(/Comentario/), ' Hablado con el dueño ');
    await user.click(confirmar);

    await waitFor(() => expect(cuerpo).toEqual({ comentario: 'Hablado con el dueño', version: 77 }));
    expect(await screen.findByText('No hay elementos detenidos.')).toBeInTheDocument();
    expect(screen.getByText(/Viajes #12 quedó liberado/)).toBeInTheDocument();
  });

  it('si cambió entre tanto, muestra el error y vuelve a pedir la lista', async () => {
    let pedidos = 0;
    servidor.use(
      http.get('/api/sharepoint/detenidos', () => {
        pedidos++;
        return HttpResponse.json([DETENIDO]);
      }),
      http.post('/api/sharepoint/detenidos/Viajes/12/liberar', () => problema(409, 'El registro fue modificado por otra persona.'))
    );
    const user = await abrirVista();
    await user.click(await screen.findByRole('button', { name: 'Liberar' }));
    await user.type(screen.getByLabelText(/Comentario/), 'ok');
    await user.click(screen.getByRole('button', { name: 'Confirmar liberación' }));

    expect(await screen.findByText(/modificado por otra persona/)).toBeInTheDocument();
    await waitFor(() => expect(pedidos).toBe(2));
  });

  it('el enlace abre la auditoría de ese elemento y se puede quitar el filtro', async () => {
    const consultas: string[] = [];
    servidor.use(
      http.get('/api/sharepoint/detenidos', () => HttpResponse.json([DETENIDO])),
      http.get('/api/auditoria', ({ request }) => {
        consultas.push(new URL(request.url).search);
        return HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 50, totalPages: 0 });
      })
    );
    const user = await abrirVista();
    await user.click(await screen.findByRole('button', { name: 'Ver auditoría' }));

    expect(await screen.findByText('Viajes #12')).toBeInTheDocument();
    await waitFor(() => expect(consultas.at(-1)).toContain('entidad=Viajes&entidadId=12'));
    await user.click(screen.getByRole('button', { name: 'Ver toda la auditoría' }));
    await waitFor(() => expect(consultas.at(-1)).not.toContain('entidad'));
  });
});
