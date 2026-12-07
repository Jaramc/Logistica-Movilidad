import { describe, it, expect, vi } from 'vitest';
import { useState } from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MoneyInput } from './MoneyInput';

describe('MoneyInput.tsx - Input Monetario con Precisión', () => {
  it('muestra valor formateado en COP al no estar en foco', () => {
    render(<MoneyInput label="Flete" value={1500000} onChange={vi.fn()} />);

    const input = screen.getByLabelText(/Flete/i) as HTMLInputElement;
    expect(input.value).toContain('1.500.000');
    expect(input.value).toContain('$');
  });

  it('muestra número plano al enfocar para edición ágil', () => {
    render(<MoneyInput label="Anticipo" value={2800000} onChange={vi.fn()} />);

    const input = screen.getByLabelText(/Anticipo/i) as HTMLInputElement;
    fireEvent.focus(input);
    expect(input.value).toBe('2800000');
  });

  it('emite el número exacto sin errores de coma flotante al cambiar el valor', () => {
    const onChange = vi.fn();
    render(<MoneyInput label="Gasto" value={0} onChange={onChange} />);

    const input = screen.getByLabelText(/Gasto/i) as HTMLInputElement;
    fireEvent.focus(input);
    fireEvent.change(input, { target: { value: '150.500,50' } });

    expect(onChange).toHaveBeenCalledWith(150500.50);
  });

  describe('H05: el foco no depende del ritmo de la máquina', () => {
    function Controlado({ inicial }: { inicial: number }) {
      const [valor, setValor] = useState(inicial);
      return (
        <>
          <button type="button">antes</button>
          <MoneyInput label="Valor aceptado" value={valor} onChange={setValor} />
          <output data-testid="valor">{valor}</output>
        </>
      );
    }

    it('al enfocar selecciona todo el texto en el mismo evento, sin esperar un setTimeout', () => {
      vi.useFakeTimers();
      try {
        render(<MoneyInput label="Valor" value={120000} onChange={vi.fn()} />);
        const input = screen.getByLabelText(/Valor/i) as HTMLInputElement;
        fireEvent.focus(input);
        // Sin avanzar los temporizadores: la selección ya cubre todo el número.
        expect(input.value).toBe('120000');
        expect(input.selectionStart).toBe(0);
        expect(input.selectionEnd).toBe('120000'.length);
      } finally {
        vi.useRealTimers();
      }
    });

    it('con Tab, lo que se escribe reemplaza el valor anterior; los puntos vuelven al salir', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={120000} />);
      const input = screen.getByLabelText(/Valor aceptado/i) as HTMLInputElement;

      await user.click(screen.getByRole('button', { name: 'antes' }));
      await user.tab();
      expect(input).toHaveFocus();
      await user.keyboard('100000');
      // Mientras se escribe no se reformatea.
      expect(input.value).toBe('100000');
      await user.tab();

      expect(input.value).toMatch(/^\$\s100\.000$/);
      expect(screen.getByTestId('valor')).toHaveTextContent('100000');
    });

    it('con clic, lo que se escribe reemplaza el valor anterior', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={120000} />);
      const input = screen.getByLabelText(/Valor aceptado/i) as HTMLInputElement;

      await user.click(input);
      expect(input.selectionStart).toBe(0);
      expect(input.selectionEnd).toBe(input.value.length);
      await user.keyboard('100000');
      expect(input.value).toBe('100000');
      fireEvent.blur(input);

      expect(input.value).toMatch(/^\$\s100\.000$/);
      expect(screen.getByTestId('valor')).toHaveTextContent('100000');
    });

    it('un segundo clic con el campo ya enfocado deja poner el cursor', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={120000} />);
      const input = screen.getByLabelText(/Valor aceptado/i) as HTMLInputElement;
      await user.click(input);
      // El segundo mouseup no se cancela: el navegador puede mover el cursor.
      const mouseUp = new MouseEvent('mouseup', { bubbles: true, cancelable: true });
      input.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
      input.dispatchEvent(mouseUp);
      expect(mouseUp.defaultPrevented).toBe(false);
    });
  });
});
