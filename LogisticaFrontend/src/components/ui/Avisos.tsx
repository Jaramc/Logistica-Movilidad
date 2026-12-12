import { useCallback, useState, type ReactNode } from 'react';
import { CheckCircle2 } from 'lucide-react';
import { MS_SALIDA } from '../../lib/movimiento';
import { AvisosContext } from './avisosContext';

const MS_VISIBLE = 4000;
const MAXIMO = 3;
let siguiente = 0;

/** Avisos de confirmación, abajo al centro. No reciben clics: nunca tapan un botón. */
export function AvisosProvider({ children }: { children: ReactNode }) {
  const [avisos, setAvisos] = useState<{ id: number; texto: string; saliendo: boolean }[]>([]);

  const avisar = useCallback((texto: string) => {
    const id = ++siguiente;
    setAvisos((a) => [...a, { id, texto, saliendo: false }].slice(-MAXIMO));
    setTimeout(() => setAvisos((a) => a.map((x) => (x.id === id ? { ...x, saliendo: true } : x))), MS_VISIBLE);
    setTimeout(() => setAvisos((a) => a.filter((x) => x.id !== id)), MS_VISIBLE + MS_SALIDA);
  }, []);

  return (
    <AvisosContext value={avisar}>
      {children}
      <div role="status" aria-label="Avisos" className="pointer-events-none fixed inset-x-0 bottom-6 z-50 flex flex-col items-center gap-2 px-4">
        {avisos.map((a) => (
          <p key={a.id} className={`flex items-center gap-2 rounded-full bg-barra px-4 py-2.5 text-sm font-medium text-white shadow-elevada ${a.saliendo ? 'animate-salir' : 'animate-aparecer'}`}>
            <CheckCircle2 className="animate-cambio h-5 w-5 shrink-0 text-emerald-400" aria-hidden="true" />
            {a.texto}
          </p>
        ))}
      </div>
    </AvisosContext>
  );
}
