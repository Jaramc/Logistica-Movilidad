import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { ZoomIn, ZoomOut } from 'lucide-react';
import { Button } from '../../../components/ui/Button';
import { acercar, ajustar, INICIAL, rectangulo, ZOOM_MAXIMO, zoomMinimo, type Encuadre } from '../encuadre';

/** El servidor la guarda de 256 × 256: con el doble queda nítida y pesa muy poco. */
const LADO = 512;
const PASO_ZOOM = 1.2;
const PASO_TECLA = 0.04;

const TECLAS: Record<string, [number, number]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };

/**
 * Encuadre de la foto antes de subirla: arrastrar para mover y acercar o alejar. Lo que se ve en el círculo es el mismo
 * lienzo que se envía. La foto original no sale del equipo: solo se sube el recorte.
 */
export function AjustarFoto({ foto, guardando, onGuardar, onCancelar, onError }: {
  foto: HTMLImageElement;
  guardando: boolean;
  onGuardar: (recorte: File) => void;
  onCancelar: () => void;
  onError: () => void;
}) {
  const medidas = { ancho: foto.naturalWidth, alto: foto.naturalHeight };
  const lienzo = useRef<HTMLCanvasElement>(null);
  const arrastre = useRef<{ x: number; y: number } | null>(null);
  const [encuadre, setEncuadre] = useState<Encuadre>(INICIAL);

  useEffect(() => {
    lienzo.current?.focus();
  }, []);

  useEffect(() => {
    const ctx = lienzo.current?.getContext('2d');
    if (!ctx) return;
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, LADO, LADO);
    ctx.imageSmoothingQuality = 'high';
    const r = rectangulo({ ancho: foto.naturalWidth, alto: foto.naturalHeight }, encuadre, LADO);
    ctx.drawImage(foto, r.x, r.y, r.ancho, r.alto);
  }, [foto, encuadre]);

  const mover = (dx: number, dy: number) => setEncuadre((e) => ajustar(medidas, { ...e, x: e.x + dx, y: e.y + dy }));
  const cambiarZoom = (zoom: (actual: number) => number) => setEncuadre((e) => acercar(medidas, e, zoom(e.zoom)));

  const alArrastrar = (e: PointerEvent<HTMLCanvasElement>) => {
    const desde = arrastre.current;
    if (!desde || guardando) return;
    const lado = e.currentTarget.getBoundingClientRect().width;
    arrastre.current = { x: e.clientX, y: e.clientY };
    mover((e.clientX - desde.x) / lado, (e.clientY - desde.y) / lado);
  };
  const soltar = () => {
    arrastre.current = null;
  };
  const conTeclado = (e: KeyboardEvent) => {
    const direccion = TECLAS[e.key];
    if (!direccion || guardando) return;
    e.preventDefault();
    mover(direccion[0] * PASO_TECLA, direccion[1] * PASO_TECLA);
  };

  const guardar = () =>
    lienzo.current?.toBlob((blob) => (blob ? onGuardar(new File([blob], 'foto.jpg', { type: 'image/jpeg' })) : onError()), 'image/jpeg', 0.92);

  const minimo = zoomMinimo(medidas);
  return (
    <div role="group" aria-label="Ajustar la foto" className="space-y-4">
      <p id="ayuda-encuadre" className="text-sm text-texto-suave">
        Arrastre la foto para moverla (o use las flechas del teclado) y acérquela o aléjela.
      </p>
      <canvas
        ref={lienzo}
        width={LADO}
        height={LADO}
        tabIndex={0}
        role="img"
        aria-label="Así quedará su foto"
        aria-describedby="ayuda-encuadre"
        className="h-64 w-64 cursor-grab touch-none rounded-full border border-borde bg-white shadow-tarjeta active:cursor-grabbing"
        onPointerDown={(e) => {
          e.currentTarget.setPointerCapture(e.pointerId);
          arrastre.current = { x: e.clientX, y: e.clientY };
        }}
        onPointerMove={alArrastrar}
        onPointerUp={soltar}
        onPointerCancel={soltar}
        onKeyDown={conTeclado}
      />
      <div className="flex w-64 items-center gap-2">
        <Button size="sm" variant="outline" aria-label="Alejar" disabled={guardando || encuadre.zoom <= minimo} onClick={() => cambiarZoom((z) => z / PASO_ZOOM)}>
          <ZoomOut className="h-4 w-4" aria-hidden="true" />
        </Button>
        <input
          type="range"
          aria-label="Acercar o alejar"
          min={minimo}
          max={ZOOM_MAXIMO}
          step="any"
          value={encuadre.zoom}
          disabled={guardando}
          onChange={(e) => {
            const zoom = Number(e.target.value);
            cambiarZoom(() => zoom);
          }}
          className="min-w-0 flex-1 accent-marca"
        />
        <Button size="sm" variant="outline" aria-label="Acercar" disabled={guardando || encuadre.zoom >= ZOOM_MAXIMO} onClick={() => cambiarZoom((z) => z * PASO_ZOOM)}>
          <ZoomIn className="h-4 w-4" aria-hidden="true" />
        </Button>
      </div>
      <div className="flex flex-wrap gap-2">
        <Button size="sm" isLoading={guardando} onClick={guardar}>
          Guardar foto
        </Button>
        <Button size="sm" variant="outline" disabled={guardando} onClick={onCancelar}>
          Cancelar
        </Button>
      </div>
    </div>
  );
}
