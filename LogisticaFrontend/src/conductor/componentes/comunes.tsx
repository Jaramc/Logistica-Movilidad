import type { ReactNode } from 'react';
import { ArrowLeft } from 'lucide-react';
import { navegar, type Ruta } from '../ruta';
import type { EstadoSoporte, EstadoViaje } from '../api/conductorApi';

export function Pantalla({ titulo, volverA, children }: { titulo: string; volverA?: Ruta; children: ReactNode }) {
  return (
    <section className="mx-auto w-full max-w-xl px-4 pb-28 pt-4" aria-labelledby="titulo-pantalla">
      <div className="mb-4 flex items-center gap-2">
        {volverA && (
          <button
            type="button"
            onClick={() => navegar(volverA)}
            className="-ml-2 flex h-12 w-12 items-center justify-center rounded-full text-slate-700 active:bg-slate-200"
            aria-label="Volver"
          >
            <ArrowLeft className="h-6 w-6" aria-hidden="true" />
          </button>
        )}
        <h1 id="titulo-pantalla" className="text-2xl font-extrabold text-slate-900">{titulo}</h1>
      </div>
      {children}
    </section>
  );
}

export function Tarjeta({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <div className={`rounded-2xl border border-slate-200 bg-white p-4 shadow-xs ${className}`}>{children}</div>;
}

/** Botón grande para el pulgar, legible al sol. */
export function BotonGrande({
  children, onClick, variante = 'principal', type = 'button', disabled, cargando, icono,
}: {
  children: ReactNode;
  onClick?: () => void;
  variante?: 'principal' | 'secundario' | 'peligro';
  type?: 'button' | 'submit';
  disabled?: boolean;
  cargando?: boolean;
  icono?: ReactNode;
}) {
  const estilos = {
    principal: 'bg-marca text-white active:bg-marca-fuerte',
    secundario: 'bg-white text-slate-900 border-2 border-slate-300 active:bg-slate-100',
    peligro: 'bg-white text-rose-800 border-2 border-rose-300 active:bg-rose-50',
  };
  return (
    <button
      type={type}
      onClick={onClick}
      disabled={disabled || cargando}
      aria-busy={cargando || undefined}
      className={`flex min-h-14 w-full items-center justify-center gap-2 rounded-2xl px-4 text-lg font-bold transition disabled:opacity-50 ${estilos[variante]}`}
    >
      {icono}
      {cargando ? 'Un momento…' : children}
    </button>
  );
}

export function Aviso({ tipo, children }: { tipo: 'error' | 'exito' | 'info' | 'alerta'; children: ReactNode }) {
  const estilos = {
    error: 'bg-rose-50 border-rose-300 text-rose-900',
    exito: 'bg-emerald-50 border-emerald-300 text-emerald-900',
    info: 'bg-blue-50 border-blue-200 text-blue-900',
    alerta: 'bg-amber-50 border-amber-300 text-amber-900',
  };
  return (
    <div role={tipo === 'error' ? 'alert' : 'status'} className={`rounded-xl border-2 p-3 text-base font-medium ${estilos[tipo]}`}>
      {children}
    </div>
  );
}

const TEXTO_ESTADO_VIAJE: Record<EstadoViaje, string> = { Abierto: 'Abierto', EnRevision: 'En revisión', Aprobado: 'Aprobado' };
const COLOR_ESTADO_VIAJE: Record<EstadoViaje, string> = {
  Abierto: 'bg-blue-100 text-blue-900',
  EnRevision: 'bg-amber-100 text-amber-900',
  Aprobado: 'bg-emerald-100 text-emerald-900',
};

export function EstadoDeViaje({ estado }: { estado: EstadoViaje }) {
  return <span className={`rounded-full px-3 py-1 text-sm font-bold ${COLOR_ESTADO_VIAJE[estado]}`}>{TEXTO_ESTADO_VIAJE[estado]}</span>;
}

const TEXTO_ESTADO_SOPORTE: Record<EstadoSoporte, string> = {
  Recibido: 'Recibido', EnRevision: 'En revisión', Aprobado: 'Aprobado', Rechazado: 'Rechazado',
};
const COLOR_ESTADO_SOPORTE: Record<EstadoSoporte, string> = {
  Recibido: 'bg-slate-100 text-slate-800',
  EnRevision: 'bg-amber-100 text-amber-900',
  Aprobado: 'bg-emerald-100 text-emerald-900',
  Rechazado: 'bg-rose-100 text-rose-900',
};

export function EstadoDeSoporte({ estado }: { estado: EstadoSoporte }) {
  return <span className={`rounded-full px-3 py-1 text-sm font-bold ${COLOR_ESTADO_SOPORTE[estado]}`}>{TEXTO_ESTADO_SOPORTE[estado]}</span>;
}

export function Cargando() {
  return <p className="py-10 text-center text-lg text-slate-600" role="status">Cargando…</p>;
}

