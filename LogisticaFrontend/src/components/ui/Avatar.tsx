import { useState } from 'react';
import { cn } from '../../lib/utils';

/** Tonos oscuros: las iniciales en blanco se leen sobre cualquiera (contraste AA). */
const COLORES = ['bg-blue-700', 'bg-emerald-700', 'bg-violet-700', 'bg-rose-700', 'bg-cyan-800', 'bg-amber-800', 'bg-indigo-700', 'bg-fuchsia-800'];

const TAMANOS = { sm: 'h-6 w-6 text-[10px]', md: 'h-9 w-9 text-xs', lg: 'h-24 w-24 text-3xl' };

function iniciales(nombre: string): string {
  const palabras = nombre.trim().split(/\s+/).filter(Boolean);
  return palabras.slice(0, 2).map((p) => [...p][0]!.toLocaleUpperCase('es')).join('') || '?';
}

/** El mismo nombre da siempre el mismo color. */
function colorDe(nombre: string): string {
  let suma = 0;
  for (const letra of nombre) suma = (suma * 31 + letra.codePointAt(0)!) % 9973;
  return COLORES[suma % COLORES.length]!;
}

interface AvatarProps {
  usuarioId: string;
  nombre: string;
  /** Versión de la foto que manda la API; sin foto, se ven las iniciales. */
  foto?: string | null;
  tamano?: keyof typeof TAMANOS;
  /** Texto para el lector de pantalla. Sin él es decorativo: el nombre ya está al lado. */
  etiqueta?: string;
  className?: string;
}

export function Avatar({ usuarioId, nombre, foto, tamano = 'md', etiqueta, className }: AvatarProps) {
  const [fallida, setFallida] = useState<string | null>(null);
  const base = cn('inline-flex shrink-0 select-none items-center justify-center rounded-full object-cover', TAMANOS[tamano], className);

  if (foto && foto !== fallida) {
    return (
      <img
        src={`/api/usuarios/${encodeURIComponent(usuarioId)}/foto?v=${encodeURIComponent(foto)}`}
        alt={etiqueta ?? ''}
        onError={() => setFallida(foto)}
        className={cn(base, 'bg-slate-200')}
      />
    );
  }
  return (
    <span className={cn(base, colorDe(nombre), 'font-bold text-white')} data-testid="avatar-iniciales"
      {...(etiqueta ? { role: 'img', 'aria-label': etiqueta } : { 'aria-hidden': true })}>
      {iniciales(nombre)}
    </span>
  );
}
