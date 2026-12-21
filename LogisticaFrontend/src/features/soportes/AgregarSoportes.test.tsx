import { describe, it, expect, beforeAll, afterAll, afterEach, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import { AgregarSoportes } from './AgregarSoportes';

beforeAll(() => {
  servidor.listen({ onUnhandledFrame: 'error' });
  // jsdom no crea URLs de objetos: basta con una cualquiera para la vista previa.
  URL.createObjectURL = vi.fn(() => 'blob:vista');
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const foto = (nombre: string) => new File([new Uint8Array([0xff, 0xd8, 0xff, 1, 2, 3])], nombre, { type: 'image/jpeg' });

describe('AgregarSoportes', () => {
  it('une frente y respaldo en un soporte y lo carga con el canal, el valor y la clave', async () => {
    const recibidos: { clave: string | null; archivos: number; canal: string | null; valor: string | null }[] = [];
    servidor.use(
      http.post('/api/viajes/7/soportes', async ({ request }) => {
        // Se lee el multipart como texto: el FormData de undici no acepta los File de jsdom.
        const cuerpo = await request.text();
        const campo = (nombre: string) => new RegExp(`name="${nombre}"\\r\\n\\r\\n([^\\r]*)`).exec(cuerpo)?.[1] ?? null;
        recibidos.push({
          clave: request.headers.get('Idempotency-Key'),
          archivos: cuerpo.split('name="archivos"').length - 1,
          canal: campo('canal'),
          valor: campo('valorDeclarado'),
        });
        return HttpResponse.json({ id: 1 }, { status: 201 });
      })
    );
    const onCargado = vi.fn();
    const user = userEvent.setup();
    montarConSesion(<AgregarSoportes viajeId={7} onCerrar={() => {}} onCargado={onCargado} />);

    await user.selectOptions(screen.getByLabelText('¿Cómo llegaron?'), 'Correspondencia');
    await user.upload(screen.getByTestId('entrada-soportes'), [foto('frente.jpg'), foto('respaldo.jpg')]);
    expect(screen.getAllByTestId('grupo-soporte')).toHaveLength(2);
    await user.click(screen.getByRole('button', { name: /Unir con el anterior/ }));
    const grupos = screen.getAllByTestId('grupo-soporte');
    expect(grupos).toHaveLength(1);
    expect(within(grupos[0]!).getAllByRole('img')).toHaveLength(2);

    await user.type(screen.getByLabelText('Valor que declaró el conductor'), '45000');
    expect(screen.getByLabelText('Valor que declaró el conductor')).toHaveDisplayValue(/45\.000/);
    await user.click(screen.getByRole('button', { name: 'Cargar soporte' }));

    await waitFor(() => expect(onCargado).toHaveBeenCalledTimes(1));
    expect(recibidos).toHaveLength(1);
    expect(recibidos[0]).toMatchObject({ archivos: 2, canal: 'Correspondencia', valor: '45000' });
    expect(recibidos[0]!.clave).toMatch(/^[0-9a-f-]{36}$/);
    expect(await screen.findByText(/Cargado\. Queda en la cola de lectura\./)).toBeInTheDocument();
  });

  it('si falla, muestra el motivo y el reintento usa la misma clave', async () => {
    const claves: (string | null)[] = [];
    servidor.use(
      http.post('/api/viajes/7/soportes', ({ request }) => {
        claves.push(request.headers.get('Idempotency-Key'));
        return claves.length === 1
          ? HttpResponse.json({ title: 'Error', detail: 'Se cayó la conexión con la base.' }, { status: 503 })
          : HttpResponse.json({ id: 2 }, { status: 201 });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<AgregarSoportes viajeId={7} onCerrar={() => {}} onCargado={() => {}} />);

    await user.upload(screen.getByTestId('entrada-soportes'), [foto('peaje.jpg')]);
    await user.type(screen.getByLabelText('Valor que declaró el conductor'), '18700');
    await user.click(screen.getByRole('button', { name: 'Cargar soporte' }));
    expect(await screen.findByText('Se cayó la conexión con la base.')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Reintentar' }));
    await waitFor(() => expect(claves).toHaveLength(2));
    expect(claves[1]).toBe(claves[0]);
  });

  it('no agrega HEIC y dice por qué', async () => {
    const user = userEvent.setup({ applyAccept: false });
    montarConSesion(<AgregarSoportes viajeId={7} onCerrar={() => {}} onCargado={() => {}} />);
    await user.upload(screen.getByTestId('entrada-soportes'), [new File(['x'], 'foto.heic', { type: 'image/heic' })]);
    expect(screen.getByText(/foto\.heic: solo se aceptan fotos JPG, PNG o WebP/)).toBeInTheDocument();
    expect(screen.queryAllByTestId('grupo-soporte')).toHaveLength(0);
  });
});
