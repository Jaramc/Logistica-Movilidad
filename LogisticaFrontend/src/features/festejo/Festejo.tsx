import './festejo.css';
import { useEffect, useState } from 'react';

const DURACION_MS = 3000;
const COPOS = 24;
const BOMBILLOS = 18;

function prefiereMenosMovimiento(): boolean {
  return typeof window !== 'undefined' && typeof window.matchMedia === 'function'
    && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

/**
 * Saludo de fiestas al iniciar sesión: nieve que cae, luces que se encienden en el borde del encabezado
 * y el mensaje "¡Felices fiestas!". Dura 3 s y se cierra antes con un clic o con Esc.
 * No bloquea el panel: la nieve y las luces no reciben clics. Con "reducir movimiento", solo el mensaje.
 * Todo es CSS con clases (sin estilos en línea ni recursos externos): la CSP no cambia.
 */
export function Festejo({ onCerrar }: { onCerrar: () => void }) {
  const [sinMovimiento] = useState(prefiereMenosMovimiento);

  useEffect(() => {
    const temporizador = window.setTimeout(onCerrar, DURACION_MS);
    const conTecla = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onCerrar();
    };
    window.addEventListener('keydown', conTecla);
    return () => {
      window.clearTimeout(temporizador);
      window.removeEventListener('keydown', conTecla);
    };
  }, [onCerrar]);

  return (
    <div className="festejo" data-sin-movimiento={sinMovimiento || undefined}>
      {!sinMovimiento && (
        <>
          <div className="festejo-luces" aria-hidden="true">
            {Array.from({ length: BOMBILLOS }, (_, i) => <span key={i} className="festejo-bombillo" />)}
          </div>
          <div className="festejo-nieve" aria-hidden="true">
            {Array.from({ length: COPOS }, (_, i) => <span key={i} className="festejo-copo" />)}
          </div>
        </>
      )}
      <button
        type="button"
        className="festejo-mensaje"
        onClick={onCerrar}
        aria-label="¡Felices fiestas! Cerrar el saludo"
      >
        <span className="festejo-estrella" aria-hidden="true">✦</span>
        <span className="festejo-titulo">¡Felices fiestas!</span>
        <span className="festejo-pie">Gracias por este año de viajes.</span>
      </button>
    </div>
  );
}
