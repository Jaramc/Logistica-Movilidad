import { CircleAlert, CircleCheck, CircleX } from 'lucide-react';
import { useCambios } from '../../lib/movimiento';
import type { Semaforo } from './viajesApi';

const ESTILO: Record<Semaforo, { clase: string; Icono: typeof CircleCheck; texto: string }> = {
  Verde: { clase: 'bg-emerald-50 text-emerald-800 border-emerald-200', Icono: CircleCheck, texto: 'Verde' },
  Amarillo: { clase: 'bg-amber-50 text-amber-900 border-amber-300', Icono: CircleAlert, texto: 'Amarillo' },
  Rojo: { clase: 'bg-rose-50 text-rose-800 border-rose-300', Icono: CircleX, texto: 'Rojo' },
};

/** Semáforo del viaje con texto e ícono, no solo color (accesibilidad). */
export function SemaforoViaje({ semaforo = 'Verde', abiertas }: { semaforo?: Semaforo; abiertas?: number }) {
  const { clase, Icono, texto } = ESTILO[semaforo];
  const cambios = useCambios(semaforo);
  return (
    <span
      className={`inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-xs font-semibold transition-colors duration-250 ${clase}`}
      aria-label={`Semáforo: ${texto}${abiertas ? `, ${abiertas} ${abiertas === 1 ? 'alerta abierta' : 'alertas abiertas'}` : ''}`}
    >
      <Icono key={cambios} className={`h-3.5 w-3.5 ${cambios > 0 ? 'animate-cambio' : ''}`} aria-hidden="true" />
      {texto}
    </span>
  );
}
