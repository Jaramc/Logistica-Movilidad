import type { ReactNode } from 'react';
import { render } from '@testing-library/react';
import { QueryClientProvider } from '@tanstack/react-query';
import { crearQueryClient } from '../lib/queryClient';
import { SesionContext, type EstadoSesion } from '../features/auth/sesionContext';
import type { UsuarioActual } from '../features/auth/authApi';
import { usuarioDePrueba } from './servidorMsw';

export function sesionCon(roles: UsuarioActual['roles']): EstadoSesion {
  return {
    usuario: usuarioDePrueba({ roles }),
    cargando: false,
    mensaje: null,
    refrescar: async () => {},
    entrar: () => {},
    cerrarSesion: async () => {},
  };
}

/** Monta un componente con React Query y una sesión con los roles indicados (Administrador por defecto). */
export function montarConSesion(ui: ReactNode, roles: UsuarioActual['roles'] = ['Administrador']) {
  document.cookie = 'XSRF-TOKEN=token-prueba; path=/';
  return render(
    <QueryClientProvider client={crearQueryClient()}>
      <SesionContext.Provider value={sesionCon(roles)}>{ui}</SesionContext.Provider>
    </QueryClientProvider>
  );
}
