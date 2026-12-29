import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { montarConSesion } from '../../test/montaje';
import { problema, servidor, usuarioDePrueba } from '../../test/servidorMsw';
import { FotoPerfil } from './components/FotoPerfil';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => { servidor.resetHandlers(); vi.restoreAllMocks(); });
// jsdom no abre imágenes ni dibuja: la foto real se prueba en e2e/pruebas/ataque/foto-perfil.spec.ts.
let abre = true;
beforeEach(() => {
  abre = true;
  URL.createObjectURL = () => 'blob:foto';
  URL.revokeObjectURL = () => {};
  HTMLImageElement.prototype.decode = () => (abre ? Promise.resolve() : Promise.reject(new Error('no es una imagen')));
  vi.spyOn(HTMLImageElement.prototype, 'naturalWidth', 'get').mockReturnValue(800);
  vi.spyOn(HTMLImageElement.prototype, 'naturalHeight', 'get').mockReturnValue(400);
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
  vi.spyOn(HTMLCanvasElement.prototype, 'toBlob').mockImplementation((listo) => listo(new Blob(['recorte'], { type: 'image/jpeg' })));
});
afterAll(() => servidor.close());

const usuario = usuarioDePrueba();
const RUTA = `/api/usuarios/${usuario.id}/foto`;
const archivo = (tipo: string, bytes = 10) => new File([new Uint8Array(bytes)], 'foto', { type: tipo });

describe('Foto de perfil', () => {
  it('sin foto ofrece subirla y no quitarla; la sube, ya ajustada, con el token CSRF', async () => {
    let token: string | null = null;
    servidor.use(http.put(RUTA, ({ request }) => {
      token = request.headers.get('X-XSRF-TOKEN');
      return HttpResponse.json({ foto: 'v1' });
    }));
    montarConSesion(<FotoPerfil usuario={usuario} />);
    expect(screen.getByRole('img', { name: /iniciales/ })).toHaveTextContent('AG');
    expect(screen.queryByRole('button', { name: 'Quitar foto' })).toBeNull();
    await userEvent.upload(screen.getByLabelText('Elegir foto'), archivo('image/png'));
    await userEvent.click(await screen.findByRole('button', { name: 'Guardar foto' }));
    await waitFor(() => expect(token).toBe('token-prueba'));
    expect(await screen.findByRole('button', { name: 'Subir foto' })).toBeInTheDocument();
  });

  it('se acerca y se aleja entre la foto completa y el máximo; cancelar no sube nada', async () => {
    montarConSesion(<FotoPerfil usuario={usuario} />);
    await userEvent.upload(screen.getByLabelText('Elegir foto'), archivo('image/jpeg'));
    const zoom = await screen.findByRole('slider', { name: 'Acercar o alejar' });
    expect(zoom).toHaveValue('1');
    await userEvent.click(screen.getByRole('button', { name: 'Acercar' }));
    expect(Number((zoom as HTMLInputElement).value)).toBeCloseTo(1.2);
    for (let i = 0; i < 5; i++) await userEvent.click(screen.getByRole('button', { name: 'Alejar' }));
    expect(zoom).toHaveValue('0.5');
    expect(screen.getByRole('button', { name: 'Alejar' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Cancelar' }));
    expect(screen.getByRole('button', { name: 'Subir foto' })).toBeInTheDocument();
  });

  it('si la imagen está dañada, lo dice', async () => {
    abre = false;
    montarConSesion(<FotoPerfil usuario={usuario} />);
    await userEvent.upload(screen.getByLabelText('Elegir foto'), archivo('image/jpeg'));
    expect(await screen.findByRole('alert')).toHaveTextContent('No se pudo abrir la foto');
  });

  it.each([
    ['otro formato', archivo('image/gif'), 'La foto debe ser JPEG, PNG o WebP.'],
    ['más de 15 MB', archivo('image/jpeg', 15 * 1024 * 1024 + 1), 'La foto supera los 15 MB.'],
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
    await userEvent.click(await screen.findByRole('button', { name: 'Guardar foto' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('La foto debe ser JPEG, PNG o WebP.');
    await userEvent.click(screen.getByRole('button', { name: 'Cancelar' }));
    await userEvent.click(screen.getByRole('button', { name: 'Quitar foto' }));
    await waitFor(() => expect(quitada).toBe(true));
  });
});
