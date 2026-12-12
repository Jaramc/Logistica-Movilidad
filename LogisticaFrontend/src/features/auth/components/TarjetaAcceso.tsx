import type { ReactNode } from 'react';

/** Marco común de las pantallas de acceso. */
export function TarjetaAcceso({ titulo, subtitulo, children }: { titulo: string; subtitulo?: string; children: ReactNode }) {
  return (
    <div className="min-h-screen bg-linear-to-b from-marca-suave to-fondo flex items-center justify-center px-4 py-10">
      <div className="tarjeta animate-aparecer w-full max-w-md p-8">
        <div className="flex items-center gap-3 mb-6">
          <div className="flex items-center justify-center w-10 h-10 bg-marca rounded-control" aria-hidden="true">
            <span className="text-white font-extrabold text-sm tracking-tight">L&M</span>
          </div>
          <div>
            <h1 className="text-lg font-bold text-slate-900">{titulo}</h1>
            {subtitulo && <p className="text-xs text-texto-suave">{subtitulo}</p>}
          </div>
        </div>
        {children}
      </div>
    </div>
  );
}
