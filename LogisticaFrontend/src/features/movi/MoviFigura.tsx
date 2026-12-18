/**
 * Movi: un tractocamión que se arma como robot. Diseño propio, con los colores del panel. Las mismas
 * piezas (remolque, cabina y ruedas) cambian de lugar; brazos, piernas y ojos solo se ven en el robot.
 */
export function MoviFigura({ forma }: { forma: 'camion' | 'robot' }) {
  return (
    <svg viewBox="0 0 96 96" className="movi-figura" data-forma={forma} aria-hidden="true" focusable="false">
      <g className="movi-extra">
        <rect x="27" y="36" width="5" height="13" rx="2.5" className="movi-articulacion" />
        <rect x="64" y="36" width="5" height="13" rx="2.5" className="movi-articulacion" />
        <rect x="38" y="64" width="6" height="15" rx="2" className="movi-articulacion" />
        <rect x="52" y="64" width="6" height="15" rx="2" className="movi-articulacion" />
      </g>
      <rect className="movi-pieza movi-remolque" x="6" y="34" width="52" height="30" rx="3" />
      <rect className="movi-pieza movi-franja" x="10" y="46" width="44" height="4" rx="2" />
      <g className="movi-pieza movi-cabina">
        <rect x="61" y="30" width="3" height="10" rx="1.5" className="movi-chimenea" />
        <rect x="60" y="40" width="26" height="24" rx="4" className="movi-carroceria" />
        <rect x="71" y="44" width="11" height="9" rx="2" className="movi-ventana" />
        <circle cx="74.5" cy="48.5" r="1.4" className="movi-ojo" />
        <circle cx="79" cy="48.5" r="1.4" className="movi-ojo" />
        <rect x="83" y="57" width="3" height="3" rx="1" className="movi-farola" />
      </g>
      {[14, 28, 66, 80].map((x, i) => (
        <g key={x} className={`movi-pieza movi-rueda movi-rueda-${i + 1}`}>
          <circle cx={x} cy="68" r="6" className="movi-llanta" />
          <circle cx={x} cy="68" r="2.2" className="movi-rin" />
        </g>
      ))}
    </svg>
  );
}
