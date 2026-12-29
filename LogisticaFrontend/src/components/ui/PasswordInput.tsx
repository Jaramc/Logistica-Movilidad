import { useEffect, useRef, useState } from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { Input, type InputProps } from './Input';

/**
 * Campo de contraseña con botón para mostrarla u ocultarla.
 * - Accesible: aria-label "Mostrar contraseña"/"Ocultar contraseña" y aria-pressed.
 * - Al enviar el formulario vuelve a ocultarla (que no quede a la vista en la pantalla siguiente).
 * - Conserva autoComplete y el nombre del campo, así el gestor de contraseñas la sigue reconociendo.
 */
export function PasswordInput(props: Omit<InputProps, 'type' | 'rightAction' | 'rightAddon'>) {
  const [visible, setVisible] = useState(false);
  const contenedor = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const formulario = contenedor.current?.querySelector('input')?.form;
    if (!formulario) return;
    const ocultar = () => setVisible(false);
    formulario.addEventListener('submit', ocultar);
    return () => formulario.removeEventListener('submit', ocultar);
  }, []);

  const etiqueta = visible ? 'Ocultar contraseña' : 'Mostrar contraseña';
  return (
    <div ref={contenedor}>
      <Input
        {...props}
        type={visible ? 'text' : 'password'}
        spellCheck={false}
        autoCapitalize="off"
        data-sin-mayusculas
        rightAction={
          <button
            type="button"
            aria-label={etiqueta}
            aria-pressed={visible}
            title={etiqueta}
            disabled={props.disabled}
            onClick={() => setVisible((v) => !v)}
            className="inline-flex h-10 w-10 items-center justify-center rounded-md text-slate-500 hover:text-slate-800 hover:bg-slate-100 focus-visible:outline focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-marca disabled:opacity-50"
          >
            {visible ? <EyeOff className="h-4 w-4" aria-hidden="true" /> : <Eye className="h-4 w-4" aria-hidden="true" />}
          </button>
        }
      />
    </div>
  );
}
