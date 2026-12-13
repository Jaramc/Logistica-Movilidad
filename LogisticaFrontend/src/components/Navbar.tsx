import React from 'react';
import { History, IdCard, LogOut, MessageSquareWarning, MonitorX, Route, ScrollText, ShieldAlert, Truck, UserCog, Users } from 'lucide-react';
import type { Vista } from '../features/auth/permisos';
import { IndicadorSincronizacion } from './IndicadorSincronizacion';
import { Avatar } from './ui/Avatar';

interface NavbarProps {
  vistas: Vista[];
  vistaActiva: Vista;
  setVistaActiva: (vista: Vista) => void;
  usuario: { id: string; nombreCompleto: string; foto?: string | null };
  rol: string;
  onCerrarSesion: () => void;
  /** Solo si este navegador está recordado: en el próximo inicio de sesión vuelve a pedir el código. */
  onOlvidarEquipo?: () => void;
  /** Solo Administrador: estado de la sincronización con SharePoint. */
  mostrarSincronizacion?: boolean;
}

const ETIQUETAS: Record<Vista, { texto: string; Icono: typeof Route }> = {
  viajes: { texto: 'Viajes', Icono: Route },
  conductores: { texto: 'Conductores', Icono: IdCard },
  vehiculos: { texto: 'Vehículos', Icono: Truck },
  historial: { texto: 'Historial', Icono: History },
  reportes: { texto: 'Reportes', Icono: MessageSquareWarning },
  usuarios: { texto: 'Usuarios', Icono: Users },
  detenidos: { texto: 'Elementos detenidos', Icono: ShieldAlert },
  auditoria: { texto: 'Auditoría', Icono: ScrollText },
  cuenta: { texto: 'Mi cuenta', Icono: UserCog },
};

const BOTON = 'group flex items-center gap-2 rounded-control px-3 py-2 text-sm font-medium transition-colors active:scale-[0.98]';
const REPOSO = 'text-slate-300 hover:bg-slate-800 hover:text-white';
const ICONO = 'h-4 w-4 shrink-0 transition-transform group-hover:scale-110';

/** El menú solo muestra lo que el rol puede usar. Es comodidad: el backend valida cada petición. */
export const Navbar: React.FC<NavbarProps> = ({ vistas, vistaActiva, setVistaActiva, usuario, rol, onCerrarSesion, onOlvidarEquipo, mostrarSincronizacion }) => {
  return (
    <header className="sobre-oscuro sticky top-0 z-40 bg-barra text-white shadow-md">
      <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-6 pb-2 pt-3">
        <div className="flex items-center gap-3">
          <div className="flex h-9 w-9 items-center justify-center rounded-control bg-marca text-sm font-extrabold tracking-tight" aria-hidden="true">
            L&M
          </div>
          <div>
            <h1 className="text-sm font-bold tracking-wide">SISTEMA LOGÍSTICO</h1>
            <p className="text-xs text-slate-400">Logística & Movilidad</p>
          </div>
          {mostrarSincronizacion && <IndicadorSincronizacion />}
        </div>

        <div className="flex items-center gap-2">
          <Avatar usuarioId={usuario.id} nombre={usuario.nombreCompleto} foto={usuario.foto} className="ring-2 ring-slate-700" />
          <div className="mr-2">
            <p className="text-xs font-semibold">{usuario.nombreCompleto}</p>
            <p className="text-[11px] text-slate-400">{rol}</p>
          </div>
          {onOlvidarEquipo && (
            <button type="button" onClick={onOlvidarEquipo} className={`${BOTON} ${REPOSO}`}>
              <MonitorX className={ICONO} aria-hidden="true" />
              Olvidar este equipo
            </button>
          )}
          <button type="button" onClick={onCerrarSesion} className={`${BOTON} ${REPOSO}`}>
            <LogOut className={ICONO} aria-hidden="true" />
            Cerrar sesión
          </button>
        </div>
      </div>

      <nav className="flex flex-wrap gap-1 px-5 pb-2.5" aria-label="Menú principal">
        {vistas.map((vista) => {
          const { texto, Icono } = ETIQUETAS[vista];
          const activa = vistaActiva === vista;
          return (
            <button
              key={vista}
              type="button"
              onClick={() => setVistaActiva(vista)}
              aria-current={activa ? 'page' : undefined}
              className={`${BOTON} ${activa ? 'bg-marca text-white shadow-sm hover:bg-marca-fuerte' : REPOSO}`}
            >
              <Icono className={ICONO} aria-hidden="true" />
              {texto}
            </button>
          );
        })}
      </nav>
    </header>
  );
};
