import { useCallback, useEffect, useState } from 'react';
import { Festejo } from '../../festejo/Festejo';
import { hayInicioDeSesionReciente, olvidarInicioDeSesion, temporadaConfigurada } from '../../festejo/temporada';
import { Navbar } from '../../../components/Navbar';
import { HistorialLiquidaciones } from '../../../components/HistorialLiquidaciones';
import { ErrorBoundary } from '../../../components/ErrorBoundary';
import { Alert } from '../../../components/ui/Alert';
import { AvisosProvider } from '../../../components/ui/Avisos';
import { Esqueleto } from '../../../components/ui/Estados';
import { ApiError } from '../../../api/types';
import { olvidarEquipo } from '../authApi';
import { useSesion } from '../sesionContext';
import { pasoDeAcceso, puedeDescargarConsolidado, veEstadoSincronizacion, vistasPermitidas, type Vista } from '../permisos';
import { ReportesConductoresPage } from '../../reportes/ReportesConductoresPage';
import { LoginPage } from './LoginPage';
import { Configurar2faPage } from './Configurar2faPage';
import { CambiarPasswordPage } from './CambiarPasswordPage';
import { MiCuentaPage } from './MiCuentaPage';
import { UsuariosPage } from '../../usuarios/UsuariosPage';
import { AuditoriaPage } from '../../auditoria/AuditoriaPage';
import { ViajesPage } from '../../viajes/ViajesPage';
import { ConductoresPage } from '../../conductores/ConductoresPage';
import { ElementosDetenidosPage } from '../../detenidos/ElementosDetenidosPage';
import type { FiltroEntidad } from '../../auditoria/auditoriaApi';
import { VehiculosPage } from '../../vehiculos/VehiculosPage';
import { Movi } from '../../movi/Movi';

/** Aplicación ya autenticada (sesión con 2FA y contraseña definitiva). */
function AplicacionAutenticada() {
  const { usuario, cerrarSesion, refrescar } = useSesion();
  const vistas = vistasPermitidas(usuario);
  const [vistaElegida, setVistaElegida] = useState<Vista | null>(null);
  const [filtroAuditoria, setFiltroAuditoria] = useState<FiltroEntidad | null>(null);
  const [aviso, setAviso] = useState<{ tipo: 'success' | 'error'; texto: string } | null>(null);
  // Saludo de fiestas solo justo después de iniciar sesión y dentro de la temporada configurada.
  const [festejo, setFestejo] = useState(() => hayInicioDeSesionReciente() && temporadaConfigurada());
  useEffect(() => olvidarInicioDeSesion(), []);
  const cerrarFestejo = useCallback(() => setFestejo(false), []);

  const olvidar = async () => {
    try {
      await olvidarEquipo();
      await refrescar();
      setAviso({ tipo: 'success', texto: 'Este equipo ya no está recordado. El próximo inicio de sesión pedirá el código.' });
    } catch (error) {
      setAviso({ tipo: 'error', texto: error instanceof ApiError ? error.getMensajeUsuario() : 'No se pudo olvidar este equipo. Intente de nuevo.' });
    }
  };
  const vistaActiva = vistaElegida && vistas.includes(vistaElegida) ? vistaElegida : vistas[0];

  if (!usuario || !vistaActiva) {
    return <p className="p-8 text-center text-slate-600">Su usuario no tiene un rol asignado. Contacte al administrador.</p>;
  }

  return (
    <AvisosProvider>
    {festejo && <Festejo onCerrar={cerrarFestejo} />}
    <div className="min-h-screen bg-fondo flex flex-col">
      <Navbar
        vistas={vistas}
        vistaActiva={vistaActiva}
        setVistaActiva={(vista) => {
          setFiltroAuditoria(null); // desde el menú, la auditoría completa
          setVistaElegida(vista);
        }}
        usuario={usuario}
        rol={usuario.roles.join(', ')}
        onCerrarSesion={() => void cerrarSesion()}
        onOlvidarEquipo={usuario.equipoRecordado ? () => void olvidar() : undefined}
        mostrarSincronizacion={veEstadoSincronizacion(usuario)}
      />

      <main className="flex-1">
        {aviso && (
          <Alert variant={aviso.tipo} onDismiss={() => setAviso(null)} className="max-w-3xl mx-auto mt-4">
            {aviso.texto}
          </Alert>
        )}
        {/* Cada vista entra con un fundido corto; ya se puede usar mientras aparece. */}
        <div key={vistaActiva} className="animate-aparecer">
        <ErrorBoundary fallbackTitle="Error en el módulo de liquidaciones">
          {vistaActiva === 'viajes' && <ViajesPage />}
          {vistaActiva === 'conductores' && <ConductoresPage />}
          {vistaActiva === 'vehiculos' && <VehiculosPage />}
          {vistaActiva === 'historial' && <HistorialLiquidaciones puedeDescargar={puedeDescargarConsolidado(usuario)} />}
          {vistaActiva === 'reportes' && <ReportesConductoresPage />}
          {vistaActiva === 'usuarios' && <UsuariosPage />}
          {vistaActiva === 'detenidos' && (
            <ElementosDetenidosPage
              onVerAuditoria={(filtro) => {
                setFiltroAuditoria(filtro);
                setVistaElegida('auditoria');
              }}
            />
          )}
          {vistaActiva === 'auditoria' && <AuditoriaPage filtro={filtroAuditoria} onQuitarFiltro={() => setFiltroAuditoria(null)} />}
          {vistaActiva === 'cuenta' && <MiCuentaPage />}
        </ErrorBoundary>
        </div>
      </main>

      <footer className="bg-white border-t border-slate-200 py-4 text-center text-xs text-texto-suave">
        Logística & Movilidad • Digitalización de Planillas de Gastos
      </footer>
      <Movi />
    </div>
    </AvisosProvider>
  );
}

/** Decide qué pantalla mostrar según /api/auth/me. */
export function PuertaDeAcceso() {
  const { usuario, cargando } = useSesion();

  if (cargando) {
    return <Esqueleto className="mx-auto mt-16 max-w-md" />;
  }

  switch (pasoDeAcceso(usuario)) {
    case 'login':
      return <LoginPage />;
    case 'configurar2fa':
      return <Configurar2faPage />;
    case 'cambiarPassword':
      return <CambiarPasswordPage />;
    default:
      return <AplicacionAutenticada />;
  }
}
