import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import type { UsuarioActual } from '../features/auth/authApi';

/** Servidor MSW compartido por las pruebas de autenticación. Cada prueba define sus handlers. */
export const servidor = setupServer(
  // El backend entrega la cookie XSRF-TOKEN; en jsdom la simulamos escribiendo document.cookie.
  http.get('/api/auth/antiforgery', () => {
    document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
    return new HttpResponse(null, { status: 204 });
  }),
  // "Viajes" es la pantalla por defecto al entrar: sin esto, cualquier prueba que monte la
  // aplicación completa dispararía una petición sin mockear. Cada prueba puede sobreescribirlo.
  http.get('/api/viajes', () => HttpResponse.json({ items: [], totalCount: 0, page: 1, pageSize: 20, totalPages: 0 })),
  // La bandeja de viajes trae los conductores para su filtro (fase 3).
  http.get('/api/conductores', () => HttpResponse.json([])),
  // Movi (el asistente) pregunta si está disponible al montar el panel.
  http.get('/api/movi/estado', () => HttpResponse.json({ disponible: false })),
  // El indicador de sincronización del encabezado (solo Administrador) lo pide al montar la app.
  http.get('/api/sharepoint/estado', () =>
    HttpResponse.json({ modo: 'Falso', mensaje: null, ultimaEjecucion: null, ultimoError: null, publicacionesPendientes: 0, listas: [] })
  )
);

export function usuarioDePrueba(cambios: Partial<UsuarioActual> = {}): UsuarioActual {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    email: 'ana@empresa.co',
    nombreCompleto: 'Ana Gómez',
    roles: ['Consulta'],
    tiene2fa: true,
    sesionConMfa: true,
    debeCambiarPassword: false,
    equipoRecordado: false,
    ...cambios,
  };
}

export const problema = (status: number, detail: string, headers: Record<string, string> = {}) =>
  HttpResponse.json({ status, title: 'Error', detail }, { status, headers: { 'content-type': 'application/problem+json', ...headers } });

export const sinSesion = () => problema(401, 'Debe iniciar sesión.');
