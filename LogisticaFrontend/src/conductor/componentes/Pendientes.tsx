import { CloudOff, RefreshCw } from 'lucide-react';
import { descartar, type Pendiente } from '../cola/colaSinSenal';
import { textoPendientes } from '../cola/textoPendientes';

export function Pendientes({ pendientes, enviando, onReintentar }: {
  pendientes: Pendiente[];
  enviando: boolean;
  onReintentar: () => void;
}) {
  const texto = textoPendientes(pendientes);
  const rechazados = pendientes.filter((p) => p.rechazo);
  if (!texto && rechazados.length === 0) return null;
  return (
    <div className="mx-auto w-full max-w-xl space-y-2 px-4 pt-3">
      {texto && (
        <div role="status" className="flex items-center gap-3 rounded-xl border-2 border-amber-300 bg-amber-50 p-3 text-amber-950">
          <CloudOff className="h-6 w-6 shrink-0" aria-hidden="true" />
          <p className="flex-1 text-base font-bold">{texto}</p>
          <button
            type="button"
            onClick={onReintentar}
            disabled={enviando}
            className="flex min-h-12 items-center gap-1 rounded-xl bg-amber-900 px-3 font-bold text-white disabled:opacity-60"
          >
            <RefreshCw className={`h-5 w-5 ${enviando ? 'animate-spin' : ''}`} aria-hidden="true" />
            {enviando ? 'Enviando…' : 'Reintentar ahora'}
          </button>
        </div>
      )}
      {rechazados.map((p) => (
        <div key={p.id} role="alert" className="rounded-xl border-2 border-rose-300 bg-rose-50 p-3 text-rose-950">
          <p className="font-bold">No se pudo enviar: {p.resumen}</p>
          <p className="mt-1">{p.rechazo}</p>
          <button
            type="button"
            onClick={() => void descartar(p.id)}
            className="mt-2 min-h-12 rounded-xl border-2 border-rose-300 bg-white px-4 font-bold text-rose-900"
          >
            Quitar de la lista
          </button>
        </div>
      ))}
    </div>
  );
}
