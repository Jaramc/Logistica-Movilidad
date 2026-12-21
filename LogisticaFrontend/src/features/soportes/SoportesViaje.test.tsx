import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { servidor } from '../../test/servidorMsw';
import { montarConSesion } from '../../test/montaje';
import { SoportesViaje } from './SoportesViaje';
import type { Soporte, SoportesViaje as SoportesViajeDatos } from './soportesApi';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  servidor.resetHandlers();
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
});
afterAll(() => servidor.close());

const SOPORTE: Soporte = {
  id: 11, viajeId: 1, tipo: 'TiquetePeaje', valorConductor: 20_000, categoriaConductor: 'PEAJES', nota: null,
  nombreVendedor: null, documentoVendedor: null, celularVendedor: null, capturadoEn: null, recibidoEn: '2026-11-02T15:00:00Z',
  estado: 'Leido', valorLeido: 18_700, nitProveedor: '800197268', dvProveedor: '4', nombreProveedor: 'PEAJE DE PRUEBA', cufe: null,
  fechaFactura: '2026-11-02', numeroFactura: null, fuenteLectura: 'Azure', confianzaLectura: 0.95, valorAceptado: null,
  justificacionAceptacion: null, aceptadoPor: null, aceptadoEn: null, motivoRechazo: null, rechazadoPor: null, rechazadoEn: null,
  editadoDespuesDeEnviar: true, version: 777,
  archivos: [{ id: 5, nombreArchivo: 'peaje.jpg', contentType: 'image/jpeg', tamanoBytes: 1000, url: '/api/soportes/11/archivos/5', original: true }],
  marcas: [{ tipo: 'A16', detalle: 'Soporte #1: el conductor escribió $20.000 y se leyó $18.700.' }],
};

function datos(cambios: Partial<SoportesViajeDatos> = {}): SoportesViajeDatos {
  return { soportes: [SOPORTE], totalAceptado: 9_000, totalPlanilla: 10_000, fotosPlanilla: [], ...cambios };
}

describe('SoportesViaje', () => {
  it('muestra miniatura, tipo, valores, proveedor, estado, marcas y totales', async () => {
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())));
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    const fila = await screen.findByTestId('soporte-11');
    expect(within(fila).getByRole('img', { name: 'Foto peaje.jpg' })).toHaveAttribute('src', '/api/soportes/11/archivos/5');
    expect(fila).toHaveTextContent('Tiquete de peaje');
    expect(fila).toHaveTextContent(/20\.000/);
    expect(fila).toHaveTextContent(/18\.700/);
    expect(fila).toHaveTextContent('PEAJE DE PRUEBA');
    expect(fila).toHaveTextContent('NIT 800197268-4');
    expect(fila).toHaveTextContent('Valor distinto');
    expect(fila).toHaveTextContent('Editado después de enviar');

    const totales = screen.getByTestId('totales-soportes');
    expect(totales).toHaveTextContent(/9\.000/);
    expect(totales).toHaveTextContent(/10\.000/);
    expect(totales).toHaveTextContent(/-\s?\$\s?1\.000|−\s?\$\s?1\.000|\$\s?-1\.000/);
  });

  it('aceptar sin cambiar el valor envía solo la versión (el servidor toma el leído)', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())),
      http.post('/api/soportes/11/aceptar', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...SOPORTE, estado: 'Aceptado', valorAceptado: 18_700 });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    await user.click(await screen.findByRole('button', { name: 'Aceptar' }));
    await user.click(screen.getByRole('button', { name: 'Confirmar aceptación' }));

    await waitFor(() => expect(cuerpo).toEqual({ valorAceptado: null, justificacion: null, version: 777 }));
  });

  it('al pasar de un soporte a otro sin cerrar, el formulario trae el valor del segundo', async () => {
    const otro: Soporte = { ...SOPORTE, id: 12, valorConductor: 50_000, valorLeido: 50_000 };
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos({ soportes: [SOPORTE, otro] }))));
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    await user.click(within(await screen.findByTestId('soporte-11')).getByRole('button', { name: 'Aceptar' }));
    expect(screen.getByLabelText('Valor aceptado')).toHaveDisplayValue(/18\.?700/);
    await user.click(within(screen.getByTestId('soporte-12')).getByRole('button', { name: 'Aceptar' }));
    expect(screen.getByLabelText('Valor aceptado')).toHaveDisplayValue(/50\.?000/);
  });

  it('aceptar otro valor exige la justificación', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())),
      http.post('/api/soportes/11/aceptar', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...SOPORTE, estado: 'Aceptado', valorAceptado: 20_000 });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    await user.click(await screen.findByRole('button', { name: 'Aceptar' }));
    const dialogo = screen.getByRole('form', { name: 'Aceptar soporte' });
    const valor = within(dialogo).getByLabelText('Valor aceptado');
    await user.clear(valor);
    await user.type(valor, '20000');
    const confirmar = within(dialogo).getByRole('button', { name: 'Confirmar aceptación' });
    expect(confirmar).toBeDisabled();

    await user.type(within(dialogo).getByLabelText(/Justificación/), 'Tiene dos peajes');
    await user.click(confirmar);

    await waitFor(() => expect(cuerpo).toEqual({ valorAceptado: 20_000, justificacion: 'Tiene dos peajes', version: 777 }));
  });

  it('rechazar exige el motivo y lo envía con la versión', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())),
      http.post('/api/soportes/11/rechazar', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...SOPORTE, estado: 'Rechazado', motivoRechazo: 'Foto ilegible' });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    await user.click(await screen.findByRole('button', { name: 'Rechazar' }));
    const confirmar = screen.getByRole('button', { name: 'Confirmar rechazo' });
    expect(confirmar).toBeDisabled();
    await user.type(screen.getByLabelText(/Motivo del rechazo/), 'Foto ilegible');
    await user.click(confirmar);

    await waitFor(() => expect(cuerpo).toEqual({ motivo: 'Foto ilegible', version: 777 }));
  });

  it('muestra quién aceptó y cuándo, y el error 409 del servidor', async () => {
    servidor.use(
      http.get('/api/viajes/1/soportes', () =>
        HttpResponse.json(datos({ soportes: [{ ...SOPORTE, estado: 'Aceptado', valorAceptado: 18_700, aceptadoPor: 'Ana Gómez', aceptadoEn: '2026-11-03T14:00:00Z' }] }))),
      http.post('/api/soportes/11/rechazar', () =>
        HttpResponse.json({ title: 'Conflicto de concurrencia', detail: 'El registro fue modificado por otra persona. Recarga e intenta de nuevo.', status: 409 }, { status: 409 }))
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    expect(await screen.findByTestId('soporte-11')).toHaveTextContent('Ana Gómez');
    await user.click(screen.getByRole('button', { name: 'Rechazar' }));
    await user.type(screen.getByLabelText(/Motivo del rechazo/), 'Otra cosa');
    await user.click(screen.getByRole('button', { name: 'Confirmar rechazo' }));
    expect(await screen.findByText(/modificado por otra persona/)).toBeInTheDocument();
  });

  it('sin permiso, o con el viaje aprobado, no hay acciones', async () => {
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())));
    const { unmount } = montarConSesion(<SoportesViaje viajeId={1} puedeRevisar={false} bloqueado={false} />, ['Consulta']);
    await screen.findByTestId('soporte-11');
    expect(screen.queryByRole('button', { name: 'Aceptar' })).toBeNull();
    unmount();

    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado />);
    await screen.findByTestId('soporte-11');
    expect(screen.queryByRole('button', { name: 'Aceptar' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Rechazar' })).toBeNull();
  });
});

describe('SoportesViaje · cargados por la oficina', () => {
  const DE_OFICINA: Soporte = {
    ...SOPORTE, id: 21, origen: 'CargadoPorOficina', canalRecepcion: 'WhatsApp', cargadoPor: 'REVISORA DE PRUEBA',
    cargadoEn: '2026-11-03T15:00:00Z', cargadoPorUsted: true, editadoDespuesDeEnviar: false, marcas: [{ tipo: 'A18', detalle: 'Cargado por la oficina.' }],
  };

  it('muestra la etiqueta con el canal y no deja aceptar a quien lo cargó', async () => {
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos({ soportes: [DE_OFICINA] }))));
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} aceptaCarga />);

    const fila = await screen.findByTestId('soporte-21');
    expect(fila).toHaveTextContent('Cargado por la oficina · WhatsApp');
    expect(within(fila).getByRole('button', { name: 'Aceptar' })).toBeDisabled();
    expect(within(fila).getByRole('button', { name: 'Rechazar' })).toBeEnabled();
  });

  it('con la excepción activa, aceptar lo propio pide la justificación y la envía', async () => {
    let cuerpo: Record<string, unknown> | null = null;
    servidor.use(
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos({ soportes: [DE_OFICINA], permitirAprobarLoCargado: true }))),
      http.post('/api/soportes/21/aceptar', async ({ request }) => {
        cuerpo = (await request.json()) as Record<string, unknown>;
        return HttpResponse.json({ ...DE_OFICINA, estado: 'Aceptado' });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} aceptaCarga />);

    await user.click(within(await screen.findByTestId('soporte-21')).getByRole('button', { name: 'Aceptar' }));
    const confirmar = screen.getByRole('button', { name: 'Confirmar aceptación' });
    expect(confirmar).toBeDisabled();
    await user.type(screen.getByLabelText(/Usted cargó este soporte/), 'Única administradora.');
    await user.click(confirmar);
    await waitFor(() => expect(cuerpo).toMatchObject({ justificacionCargaPropia: 'Única administradora.', version: 777 }));
  });

  it('filtra por origen y por canal', async () => {
    const correo: Soporte = { ...DE_OFICINA, id: 22, canalRecepcion: 'Correo' };
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos({ soportes: [SOPORTE, DE_OFICINA, correo] }))));
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} aceptaCarga />);

    await screen.findByTestId('soporte-11');
    await user.selectOptions(screen.getByLabelText('Filtrar por origen'), 'Oficina');
    expect(screen.queryByTestId('soporte-11')).not.toBeInTheDocument();
    expect(screen.getByTestId('soporte-21')).toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Filtrar por canal'), 'Correo');
    expect(screen.queryByTestId('soporte-21')).not.toBeInTheDocument();
    expect(screen.getByTestId('soporte-22')).toBeInTheDocument();
  });

  it('"Agregar soportes" solo aparece en viajes con soportes y sin aprobar', async () => {
    servidor.use(http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos())));
    const { unmount } = montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);
    await screen.findByTestId('soporte-11');
    expect(screen.queryByRole('button', { name: 'Agregar soportes' })).not.toBeInTheDocument();
    unmount();

    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} aceptaCarga />);
    expect(await screen.findByRole('button', { name: 'Agregar soportes' })).toBeInTheDocument();
  });

  it('borra un soporte sin leer que cargó quien ve', async () => {
    let borrado: Record<string, unknown> | null = null;
    const recibido: Soporte = { ...DE_OFICINA, estado: 'Recibido', valorLeido: null, puedeCorregirCarga: true };
    servidor.use(
      http.get('/api/viajes/1/soportes', () => HttpResponse.json(datos({ soportes: [recibido] }))),
      http.post('/api/soportes/21/borrar', async ({ request }) => {
        borrado = (await request.json()) as Record<string, unknown>;
        return new HttpResponse(null, { status: 204 });
      })
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} aceptaCarga />);

    await user.click(within(await screen.findByTestId('soporte-21')).getByRole('button', { name: 'Borrar' }));
    await user.click(screen.getByRole('button', { name: 'Confirmar borrado' }));
    await waitFor(() => expect(borrado).toEqual({ motivo: null, version: 777 }));
  });
});

describe('SoportesViaje · canal de cada soporte', () => {
  it('muestra si llegó por la app, por la oficina o por SharePoint, y filtra por canal', async () => {
    servidor.use(
      http.get('/api/viajes/1/soportes', () =>
        HttpResponse.json(
          datos({
            soportes: [
              { ...SOPORTE, id: 31, canal: 'App' },
              { ...SOPORTE, id: 32, canal: 'SharePoint' },
              { ...SOPORTE, id: 33, canal: 'Oficina', origen: 'CargadoPorOficina', canalRecepcion: 'Correo' },
            ],
          }),
        ),
      ),
    );
    const user = userEvent.setup();
    montarConSesion(<SoportesViaje viajeId={1} puedeRevisar bloqueado={false} />);

    expect(await screen.findByTestId('soporte-31')).toHaveTextContent('App del conductor');
    expect(screen.getByTestId('soporte-32')).toHaveTextContent('SharePoint (antiguo)');
    expect(screen.getByTestId('soporte-33')).toHaveTextContent('Cargado por la oficina · Correo');

    await user.selectOptions(screen.getByLabelText('Filtrar por origen'), 'App');
    expect(screen.getByTestId('soporte-31')).toBeInTheDocument();
    expect(screen.queryByTestId('soporte-32')).toBeNull();
    expect(screen.queryByTestId('soporte-33')).toBeNull();
  });
});
