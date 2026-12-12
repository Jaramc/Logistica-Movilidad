import { Component, useEffect, useState, type ReactNode } from 'react';
import { MS_SALIDA, sinMovimiento } from '../../lib/movimiento';

/** Mientras sale, conserva lo último que mostró (al cerrar, el contenido ya suele ser null). */
class Conservar extends Component<{ saliendo: boolean; children: ReactNode }> {
  override shouldComponentUpdate(siguiente: { saliendo: boolean }) {
    return !siguiente.saliendo;
  }
  override render() {
    return this.props.children;
  }
}

/**
 * Panel que entra y sale con una transición corta. Al cerrarse queda inerte (ni clics ni teclado ni lector de
 * pantalla) y no retrasa nada: la acción ya ocurrió.
 */
export function Presencia({ abierto, children, className = '' }: { abierto: boolean; children: ReactNode; className?: string }) {
  const [montado, setMontado] = useState(abierto);
  const [previo, setPrevio] = useState(abierto);
  // Cada apertura monta el contenido de nuevo: un formulario reabierto mientras salía no conserva lo escrito.
  const [apertura, setApertura] = useState(0);
  if (abierto !== previo) {
    setPrevio(abierto);
    if (abierto) {
      setMontado(true);
      setApertura(apertura + 1);
    }
  }
  if (!abierto && montado && sinMovimiento()) setMontado(false);

  useEffect(() => {
    if (abierto || !montado) return;
    const espera = setTimeout(() => setMontado(false), MS_SALIDA);
    return () => clearTimeout(espera);
  }, [abierto, montado]);

  if (!abierto && !montado) return null;
  return (
    <div key={apertura} className={`${abierto ? 'animate-aparecer' : 'animate-salir'} ${className}`} inert={!abierto}>
      <Conservar saliendo={!abierto}>{children}</Conservar>
    </div>
  );
}
