import React, { forwardRef, useId } from 'react';
import { cn } from '../../lib/utils';

export interface InputProps extends React.InputHTMLAttributes<HTMLInputElement> {
  label?: string;
  error?: string;
  helperText?: string;
  leftAddon?: React.ReactNode;
  rightAddon?: React.ReactNode;
  /** Control interactivo a la derecha del campo (p. ej. mostrar la contraseña). A diferencia de
   * rightAddon, recibe clics. */
  rightAction?: React.ReactNode;
}

export const Input = forwardRef<HTMLInputElement, InputProps>(
  (
    {
      className,
      label,
      error,
      helperText,
      leftAddon,
      rightAddon,
      rightAction,
      id,
      disabled,
      required,
      ...props
    },
    ref
  ) => {
    const generatedId = useId();
    const inputId = id || generatedId;
    const errorId = `${inputId}-error`;
    const helperId = `${inputId}-helper`;

    return (
      <div className="w-full">
        {label && (
          <label
            htmlFor={inputId}
            className="block text-xs font-bold text-slate-600 uppercase tracking-wider mb-1.5"
          >
            {label}
            {required && <span className="text-rose-700 ml-1" aria-hidden="true">*</span>}
          </label>
        )}

        <div className="relative">
          {leftAddon && (
            <div className="absolute inset-y-0 left-0 pl-3 flex items-center pointer-events-none text-texto-suave">
              {leftAddon}
            </div>
          )}

          <input
            ref={ref}
            id={inputId}
            disabled={disabled}
            aria-invalid={!!error}
            aria-describedby={error ? errorId : helperText ? helperId : undefined}
            className={cn(
              'campo block w-full text-sm text-slate-900 min-h-[44px]',
              'disabled:bg-slate-50 disabled:text-slate-500 disabled:cursor-not-allowed',
              error && 'border-rose-400 bg-rose-50/20',
              leftAddon ? 'pl-9' : 'pl-3.5',
              rightAction ? 'pr-12' : rightAddon ? 'pr-9' : 'pr-3.5',
              'py-2.5',
              className
            )}
            {...props}
          />

          {rightAction && <div className="absolute inset-y-0 right-0 flex items-center pr-1">{rightAction}</div>}

          {!rightAction && rightAddon && (
            <div className="absolute inset-y-0 right-0 pr-3 flex items-center pointer-events-none text-texto-suave">
              {rightAddon}
            </div>
          )}
        </div>

        {error && (
          <p id={errorId} className="mt-1 text-xs text-rose-700 font-medium flex items-center gap-1" role="alert">
            {error}
          </p>
        )}

        {!error && helperText && (
          <p id={helperId} className="mt-1 text-xs text-texto-suave">
            {helperText}
          </p>
        )}
      </div>
    );
  }
);

Input.displayName = 'Input';

