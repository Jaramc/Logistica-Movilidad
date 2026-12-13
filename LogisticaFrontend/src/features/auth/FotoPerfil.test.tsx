import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { montarConSesion } from '../../test/montaje';
import { problema, servidor, usuarioDePrueba } from '../../test/servidorMsw';
import { FotoPerfil } from './components/FotoPerfil';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const usuario = usuarioDePrueba();
const RUTA = `/api/usuarios/${usuario.id}/foto`;
const archivo = (tipo: string, bytes = 10) => new File([new Uint8Array(bytes)], 'foto', { type: tipo });

describe('Foto de perfil', () => {
  it('sin foto ofrece subirla y no quitarla; la sube con el token CSRF', async () => {
    let token: string | null = null;
    servidor.use(http.put(RUTA, ({ request }) => {
      token = request.headers.get('X-XSRF-TOKEN');
      return HttpResponse.json({ foto: 'v1' });
    }));
    montarConSesion(<FotoPerfil usuario={usuario} />);
    expect(screen.getByRole('img', { name: /iniciales/ })).toHaveTextContent('AG');
    expect(screen.queryByRole('button', { name: 'Quitar foto' })).toBeNull();
    await userEvent.upload(screen.getByLabelText('Elegir foto'), archivo('image/png'));
    await waitFor(() => expect(token).toBe('token-prueba'));
  });

  it.each([
    ['otro formato', archivo('image/gif'), 'La foto debe ser JPEG, PNG o WebP.'],
    ['más de 2 MB', archivo('image/jpeg', 2 * 1024 * 1024 + 1), 'La foto supera los 2 MB.'],
  ])('con %s avisa sin llamar al servidor', async (_, elegido, mensaje) => {
    montarConSesion(<FotoPerfil usuario={usuario} />); // una petición sin simular haría fallar la prueba
    await userEvent.setup({ applyAccept: false }).upload(screen.getByLabelText('Elegir foto'), elegido);
    expect(await screen.findByRole('alert')).toHaveTextContent(mensaje);
  });

  it('muestra el motivo del servidor, y con foto permite quitarla', async () => {
    let quitada = false;
    servidor.use(
      http.put(RUTA, () => problema(415, 'La foto debe ser JPEG, PNG o WebP.')),
      http.delete(RUTA, () => {
        quitada = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    montarConSesion(<FotoPerfil usuario={{ ...usuario, foto: 'v1' }} />);
    await userEvent.upload(screen.getByLabelText('Elegir foto'), archivo('image/jpeg'));
    expect(await screen.findByRole('alert')).toHaveTextContent('La foto debe ser JPEG, PNG o WebP.');
    await userEvent.click(screen.getByRole('button', { name: 'Quitar foto' }));
    await waitFor(() => expect(quitada).toBe(true));
  });
});
