import { describe, it, expect, beforeAll, afterAll, afterEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import { QueryClientProvider } from '@tanstack/react-query';
import { http, HttpResponse } from 'msw';
import { crearQueryClient } from '../lib/queryClient';
import { servidor } from '../test/servidorMsw';
import { IndicadorSincronizacion } from './IndicadorSincronizacion';
import { Navbar } from './Navbar';
import type { EstadoSincronizacion } from '../features/reportes/reportesApi';

beforeAll(() => servidor.listen({ onUnhandledFrame: 'error' }));
afterEach(() => servidor.resetHandlers());
afterAll(() => servidor.close());

const BASE: EstadoSincronizacion = {
  modo: 'Real', mensaje: null, ultimaEjecucion: new Date().toISOString(), ultimoError: null, publicacionesPendientes: 0, listas: [],
};

function montar(ui: React.ReactNode) {
  return render(<QueryClientProvider client={crearQueryClient()}>{ui}</QueryClientProvider>);
}

describe('IndicadorSincronizacion', () => {
  it('muestra cuándo fue la última sincronización y lo que falta publicar', async () => {
    servidor.use(http.get('/api/sharepoint/estado', () => HttpResponse.json({ ...BASE, publicacionesPendientes: 3 })));
    montar(<IndicadorSincronizacion />);
    const indicador = await screen.findByTestId('indicador-sincronizacion');
    expect(indicador).toHaveTextContent('Sincronizado hace menos de un minuto');
    expect(indicador).toHaveTextContent('3 por publicar');
  });

  it('con error muestra el aviso y el detalle en el título', async () => {
    servidor.use(http.get('/api/sharepoint/estado', () => HttpResponse.json({ ...BASE, ultimoError: 'Soportes: SharePoint respondió 429.' })));
    montar(<IndicadorSincronizacion />);
    const indicador = await screen.findByTestId('indicador-sincronizacion');
    expect(indicador).toHaveTextContent('Sincronización con errores');
    expect(indicador).toHaveAttribute('title', 'Último error: Soportes: SharePoint respondió 429.');
  });

  it('en Production sin SharePoint muestra "Sincronización con SharePoint deshabilitada"', async () => {
    servidor.use(http.get('/api/sharepoint/estado', () =>
      HttpResponse.json({ ...BASE, modo: 'Deshabilitado', mensaje: 'Sincronización con SharePoint deshabilitada', ultimaEjecucion: null })));
    montar(<IndicadorSincronizacion />);
    expect(await screen.findByTestId('indicador-sincronizacion')).toHaveTextContent('Sincronización con SharePoint deshabilitada');
  });

  it('con el falso aclara que es simulado', async () => {
    servidor.use(http.get('/api/sharepoint/estado', () => HttpResponse.json({ ...BASE, modo: 'Falso' })));
    montar(<IndicadorSincronizacion />);
    expect(await screen.findByTestId('indicador-sincronizacion')).toHaveTextContent('(simulado)');
  });

  it('el Navbar solo lo muestra si se le pide (Administrador)', async () => {
    const props = { vistas: ['viajes' as const], vistaActiva: 'viajes' as const, setVistaActiva: () => {}, usuario: { id: 'a1', nombreCompleto: 'Ana' }, rol: 'Revisor', onCerrarSesion: () => {} };
    const { unmount } = montar(<Navbar {...props} />);
    expect(screen.queryByTestId('indicador-sincronizacion')).toBeNull();
    unmount();

    servidor.use(http.get('/api/sharepoint/estado', () => HttpResponse.json(BASE)));
    montar(<Navbar {...props} mostrarSincronizacion />);
    expect(await screen.findByTestId('indicador-sincronizacion')).toBeInTheDocument();
  });
});
