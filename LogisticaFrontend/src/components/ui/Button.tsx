import React, { forwardRef } from 'react';
import { cn } from '../../lib/utils';
import { RefreshCw } from 'lucide-react';

export interface ButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: 'primary' | 'secondary' | 'outline' | 'danger' | 'ghost' | 'success';
  size?: 'sm' | 'md' | 'lg';
  isLoading?: boolean;
  loadingText?: string;
  leftIcon?: React.ReactNode;
  rightIcon?: React.ReactNode;
}

export const Button = forwardRef<HTMLButtonElement, ButtonProps>(
  (
    {
      className,
      variant = 'primary',
      size = 'md',
      isLoading = false,
      loadingText,
      leftIcon,
      rightIcon,
      disabled,
      children,
      type = 'button',
      ...props
    },
    ref
  ) => {
    const baseStyles =
      'inline-flex items-center justify-center font-semibold rounded-control transition disabled:opacity-50 disabled:cursor-not-allowed disabled:shadow-none select-none active:not-disabled:scale-[0.98]';

    const variants = {
      primary:
        'bg-marca not-disabled:hover:bg-marca-fuerte text-white shadow-xs not-disabled:hover:shadow-md border border-transparent',
      secondary:
        'bg-slate-100 not-disabled:hover:bg-slate-200 text-slate-800 border border-transparent',
      outline:
        'bg-white not-disabled:hover:bg-marca-suave not-disabled:hover:border-marca not-disabled:hover:text-marca-fuerte text-slate-700 border border-slate-300 shadow-2xs',
      danger:
        'bg-peligro not-disabled:hover:bg-rose-800 text-white shadow-xs not-disabled:hover:shadow-md border border-transparent',
      ghost:
        'bg-transparent not-disabled:hover:bg-slate-100 text-slate-700 border border-transparent',
      success:
        'bg-exito not-disabled:hover:bg-emerald-800 text-white shadow-xs not-disabled:hover:shadow-md border border-transparent',
    };

    const sizes = {
      sm: 'text-xs px-3 py-1.5 gap-1.5 min-h-[36px]',
      md: 'text-sm px-4 py-2.5 gap-2 min-h-[44px]', // Cumple WCAG target >= 44px
      lg: 'text-base px-6 py-3.5 gap-2.5 min-h-[48px]',
    };

    return (
      <button
        ref={ref}
        type={type}
        disabled={disabled || isLoading}
        aria-busy={isLoading || undefined}
        className={cn(baseStyles, variants[variant], sizes[size], className)}
        {...props}
      >
        {isLoading ? (
          <>
            <RefreshCw className="w-4 h-4 animate-spin shrink-0" aria-hidden="true" />
            <span>{loadingText || children}</span>
          </>
        ) : (
          <>
            {leftIcon && <span className="shrink-0">{leftIcon}</span>}
            <span>{children}</span>
            {rightIcon && <span className="shrink-0">{rightIcon}</span>}
          </>
        )}
      </button>
    );
  }
);

Button.displayName = 'Button';

