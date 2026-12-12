import type { ReactNode } from 'react';
import type { LucideIcon } from 'lucide-react';
import { useCambios } from '../../lib/movimiento';
import { cn } from '../../lib/utils';

const barra = 'block h-3.5 rounded-full bg-slate-200';
const ANCHOS = ['w-3/4', 'w-1/2', 'w-2/3', 'w-5/6'];

/** Carga de una sección. Aparece con un pequeño retraso: si los datos llegan enseguida, no parpadea. */
export function Esqueleto({ texto = 'Cargando…', lineas = 4, className }: { texto?: string; lineas?: number; className?: string }) {
  return (
    <div className={cn('tarjeta p-5', className)}>
      <span className="sr-only">{texto}</span>
      <div className="animate-esqueleto space-y-4" aria-hidden="true">
        {Array.from({ length: lineas }, (_, i) => (
          <span key={i} className={`${barra} ${ANCHOS[i % ANCHOS.length]}`} />
        ))}
      </div>
    </div>
  );
}

/** Carga de una tabla: una sola fila que imita las que vienen. */
export function FilaEsqueleto({ columnas, filas = 5 }: { columnas: number; filas?: number }) {
  return (
    <tr>
      <td colSpan={columnas} className="px-4 py-2">
        <span className="sr-only">Cargando…</span>
        <div className="animate-esqueleto divide-y divide-slate-100" aria-hidden="true">
          {Array.from({ length: filas }, (_, f) => (
            <div key={f} className="flex gap-6 py-3.5">
              {Array.from({ length: Math.min(columnas, 6) }, (_, c) => (
                <span key={c} className="flex-1">
                  <span className={`${barra} ${ANCHOS[(f + c) % ANCHOS.length]}`} />
                </span>
              ))}
            </div>
          ))}
        </div>
      </td>
    </tr>
  );
}

interface VacioProps {
  icono: LucideIcon;
  titulo: string;
  children?: ReactNode;
}

export function EstadoVacio({ icono: Icono, titulo, children }: VacioProps) {
  return (
    <div className="animate-aparecer flex flex-col items-center px-4 py-10 text-center">
      <span className="mb-3 flex h-12 w-12 items-center justify-center rounded-full bg-marca-suave text-marca">
        <Icono className="h-6 w-6" aria-hidden="true" />
      </span>
      <p className="text-sm font-semibold text-slate-700">{titulo}</p>
      {children && <p className="mt-1 max-w-md text-sm text-texto-suave">{children}</p>}
    </div>
  );
}

export function FilaVacia({ columnas, ...resto }: VacioProps & { columnas: number }) {
  return (
    <tr>
      <td colSpan={columnas}>
        <EstadoVacio {...resto} />
      </td>
    </tr>
  );
}

const TONOS = {
  neutro: 'bg-slate-100 text-slate-700',
  azul: 'bg-blue-50 text-blue-800',
  verde: 'bg-emerald-50 text-emerald-800',
  ambar: 'bg-amber-50 text-amber-900',
  rojo: 'bg-rose-50 text-rose-800',
};

export type Tono = keyof typeof TONOS;

/** Estado en texto sobre un color suave. Si cambia mientras se mira, el texto nuevo entra con un pequeño golpe. */
export function Pastilla({ tono, children }: { tono: Tono; children: string }) {
  const cambios = useCambios(children);
  return (
    <span className={`inline-flex whitespace-nowrap rounded-full px-2.5 py-0.5 text-xs font-semibold transition-colors ${TONOS[tono]}`}>
      <span key={cambios} className={cambios > 0 ? 'animate-cambio' : undefined}>
        {children}
      </span>
    </span>
  );
}
