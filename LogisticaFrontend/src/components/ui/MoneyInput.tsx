import React, { useState, useRef, forwardRef, useId, useLayoutEffect, useImperativeHandle } from 'react';
import { cn } from '../../lib/utils';
import { parseCOP, formatCOP } from '../../features/planillas/utils/money';
import { agruparMiles, formatearMientrasEscribe } from './montoMientrasEscribe';

export interface MoneyInputProps extends Omit<React.InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange'> {
  label?: string;
  error?: string;
  helperText?: string;
  value: number | string;
  onChange: (valorNumerico: number) => void;
  permiteNegativos?: boolean;
}

/**
 * Campo de dinero en pesos. Muestra los puntos de miles mientras se escribe (1.590.402) sin mover el
 * cursor; a la API siempre va el número limpio (onChange recibe un number, nunca texto con puntos).
 */
export const MoneyInput = forwardRef<HTMLInputElement, MoneyInputProps>(
  (
    {
      className,
      label,
      error,
      helperText,
      value,
      onChange,
      id,
      disabled,
      required,
      permiteNegativos = false,
      ...props
    },
    ref
  ) => {
    const generatedId = useId();
    const inputId = id || generatedId;
    const errorId = `${inputId}-error`;

    const campo = useRef<HTMLInputElement>(null);
    useImperativeHandle(ref, () => campo.current!, []);

    const [estaEnFoco, setEstaEnFoco] = useState(false);
    const [textoLocal, setTextoLocal] = useState('');
    const cursorPendiente = useRef<number | null>(null);

    const bigValActual = parseCOP(value);
    const valorFormateado = bigValActual.eq(0) ? '' : formatCOP(bigValActual);
    const textoEditable = (n: ReturnType<typeof parseCOP>) => {
      if (n.eq(0)) return '';
      const entero = n.abs().round(0, 1).toFixed(0);
      return (n.lt(0) && permiteNegativos ? '-' : '') + agruparMiles(entero);
    };
    const valorAMostrar = estaEnFoco ? textoLocal : valorFormateado;

    // Después de cada cambio React reescribe el valor y el cursor salta al final: se devuelve a su sitio
    // antes de pintar, para que no se vea el salto.
    useLayoutEffect(() => {
      const posicion = cursorPendiente.current;
      const input = campo.current;
      if (posicion === null || !input || document.activeElement !== input) return;
      cursorPendiente.current = null;
      input.setSelectionRange(posicion, posicion);
    });

    const aplicar = (crudo: string, cursor: number) => {
      const resultado = formatearMientrasEscribe(crudo, cursor, permiteNegativos);
      if (!resultado) {
        // Demasiados dígitos: React devuelve el campo al texto anterior al terminar el evento; luego se
        // deja el cursor donde estaba.
        const anterior = Math.max(0, cursor - (crudo.length - textoLocal.length));
        queueMicrotask(() => campo.current?.setSelectionRange(anterior, anterior));
        return;
      }
      cursorPendiente.current = resultado.cursor;
      setTextoLocal(resultado.texto);
      onChange(resultado.numero);
    };

    // H05: el foco no puede depender del ritmo de la máquina. Al enfocar, el texto editable se pone en el
    // campo y se selecciona todo en el mismo evento (sin setTimeout): la primera tecla siempre reemplaza
    // el valor. React encuentra el mismo texto al redibujar y no mueve la selección.
    const clicSinFoco = useRef(false);
    const enCentavos = useRef(false);

    const handleMouseDown = (e: React.MouseEvent<HTMLInputElement>) => {
      clicSinFoco.current = document.activeElement !== e.currentTarget;
    };

    const handleFocus = (e: React.FocusEvent<HTMLInputElement>) => {
      const val = textoEditable(bigValActual);
      e.target.value = val;
      e.target.select();
      cursorPendiente.current = null;
      enCentavos.current = false;
      setTextoLocal(val);
      setEstaEnFoco(true);
    };

    // Con clic, el navegador pone el cursor al soltar el botón y deshace la selección: se evita solo en
    // el clic que dio el foco.
    const handleMouseUp = (e: React.MouseEvent<HTMLInputElement>) => {
      if (!clicSinFoco.current) return;
      clicSinFoco.current = false;
      e.preventDefault();
    };

    // Borrar justo al lado de un punto borra el dígito vecino; si no, el formato volvería a poner el
    // punto y la tecla parecería no hacer nada.
    const handleKeyDown = (e: React.KeyboardEvent<HTMLInputElement>) => {
      const input = e.currentTarget;
      const inicio = input.selectionStart ?? 0;
      const alFinal = inicio === input.value.length && inicio === input.selectionEnd;

      // Pesos sin decimales: una coma al final abre los "centavos" y los dígitos que siguen se descartan,
      // en vez de sumarse al número (1.234,5 sería 12.345). Cualquier otra tecla vuelve a lo normal.
      if (e.key === ',' || (e.key === '.' && enCentavos.current)) {
        e.preventDefault();
        if (alFinal) enCentavos.current = true;
        return;
      }
      if (enCentavos.current && /^\d$/.test(e.key) && alFinal) {
        e.preventDefault();
        return;
      }
      if (e.key.length !== 1 || !/\d/.test(e.key)) enCentavos.current = false;

      if (inicio !== input.selectionEnd) return;
      if (e.key === 'Backspace' && inicio > 0 && input.value[inicio - 1] === '.') {
        input.setSelectionRange(inicio - 1, inicio - 1);
      } else if (e.key === 'Delete' && input.value[inicio] === '.') {
        input.setSelectionRange(inicio + 1, inicio + 1);
      }
    };

    const handleChange = (e: React.ChangeEvent<HTMLInputElement>) => {
      const input = e.target;
      aplicar(input.value, input.selectionStart ?? input.value.length);
    };

    // Lo pegado se lee como un monto ("1.590.402", "1590402", "$ 1.590.402,50"), no dígito por dígito:
    // así una coma decimal no se convierte en más dígitos.
    const handlePaste = (e: React.ClipboardEvent<HTMLInputElement>) => {
      const pegado = e.clipboardData.getData('text');
      if (!pegado) return;
      e.preventDefault();
      const monto = parseCOP(pegado).abs().round(0, 1).toFixed(0);
      const digitos = monto === '0' && !/\d/.test(pegado) ? '' : monto;
      const input = e.currentTarget;
      const inicio = input.selectionStart ?? input.value.length;
      const fin = input.selectionEnd ?? inicio;
      const crudo = input.value.slice(0, inicio) + digitos + input.value.slice(fin);
      const digitosAntes = input.value.slice(0, inicio).replace(/\D/g, '').length + digitos.length;
      // Cursor expresado en el texto crudo: justo después de lo pegado.
      let cursor = 0;
      for (let vistos = 0; cursor < crudo.length && vistos < digitosAntes; cursor++) {
        if (/\d/.test(crudo[cursor]!)) vistos++;
      }
      aplicar(crudo, cursor);
    };

    const handleBlur = () => {
      clicSinFoco.current = false;
      enCentavos.current = false;
      cursorPendiente.current = null;
      setEstaEnFoco(false);
    };

    return (
      <div className="w-full">
        {label && (
          <label
            htmlFor={inputId}
            className="block text-xs font-bold text-slate-600 uppercase tracking-wider mb-1.5"
          >
            {label}
            {required && <span className="text-rose-500 ml-1" aria-hidden="true">*</span>}
          </label>
        )}

        <div className="relative">
          <span
            className="absolute inset-y-0 left-0 pl-3 flex items-center pointer-events-none text-texto-suave font-semibold text-sm"
            aria-hidden="true"
          >
            $
          </span>

          <input
            ref={campo}
            id={inputId}
            type="text"
            inputMode="numeric"
            autoComplete="off"
            disabled={disabled}
            value={valorAMostrar}
            placeholder="0"
            onMouseDown={handleMouseDown}
            onMouseUp={handleMouseUp}
            onFocus={handleFocus}
            onKeyDown={handleKeyDown}
            onChange={handleChange}
            onPaste={handlePaste}
            onBlur={handleBlur}
            aria-invalid={!!error}
            aria-describedby={error ? errorId : undefined}
            className={cn(
              'campo block w-full font-mono font-semibold text-sm text-slate-900 min-h-[44px] pl-8 pr-3.5 py-2.5',
              'disabled:bg-slate-50 disabled:text-slate-400 disabled:cursor-not-allowed',
              error && 'border-rose-400 bg-rose-50/20',
              className
            )}
            {...props}
          />
        </div>

        {error && (
          <p id={errorId} className="mt-1 text-xs text-rose-600 font-medium" role="alert">
            {error}
          </p>
        )}

        {!error && helperText && (
          <p className="mt-1 text-xs text-texto-suave">
            {helperText}
          </p>
        )}
      </div>
    );
  }
);

MoneyInput.displayName = 'MoneyInput';
