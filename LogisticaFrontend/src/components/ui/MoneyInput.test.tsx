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

  it('al enfocar muestra el número con puntos, sin el signo de pesos', () => {
    render(<MoneyInput label="Anticipo" value={2800000} onChange={vi.fn()} />);

    const input = screen.getByLabelText(/Anticipo/i) as HTMLInputElement;
    fireEvent.focus(input);
    expect(input.value).toBe('2.800.000');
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
        expect(input.value).toBe('120.000');
        expect(input.selectionStart).toBe(0);
        expect(input.selectionEnd).toBe('120.000'.length);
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
      expect(input.value).toBe('100.000');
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
      expect(input.value).toBe('100.000');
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

  describe('puntos de miles mientras se escribe', () => {
    function Controlado({ inicial = 0, negativos = false }: { inicial?: number; negativos?: boolean }) {
      const [valor, setValor] = useState(inicial);
      return (
        <>
          <MoneyInput label="Monto" value={valor} onChange={setValor} permiteNegativos={negativos} />
          <output data-testid="valor">{String(valor)}</output>
        </>
      );
    }
    const campo = () => screen.getByLabelText(/Monto/i) as HTMLInputElement;
    const valor = () => screen.getByTestId('valor').textContent;

    it('pone los puntos con cada dígito y a la API va el número limpio', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.keyboard('1590402');
      expect(campo().value).toBe('1.590.402');
      expect(valor()).toBe('1590402');
    });

    it('escribir en medio del número no manda el cursor al final', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={159040} />);
      await user.click(campo());
      // "159.040" → cursor después del 9 (posición 3) → escribe 2.
      campo().setSelectionRange(3, 3);
      await user.keyboard('2');
      expect(campo().value).toBe('1.592.040');
      expect(campo().selectionStart).toBe(5); // justo después del 2, pasando el punto nuevo
      expect(valor()).toBe('1592040');
    });

    it('borrar en medio deja el cursor en su sitio y quita el punto que sobra', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={1590402} />);
      await user.click(campo());
      campo().setSelectionRange(3, 3); // "1.5|90.402"
      await user.keyboard('{Backspace}');
      expect(campo().value).toBe('190.402');
      expect(campo().selectionStart).toBe(1);
      expect(valor()).toBe('190402');
    });

    it('borrar justo después de un punto borra el dígito anterior', async () => {
      const user = userEvent.setup();
      render(<Controlado inicial={1590402} />);
      await user.click(campo());
      campo().setSelectionRange(2, 2); // "1.|590.402"
      await user.keyboard('{Backspace}');
      expect(campo().value).toBe('590.402');
      expect(valor()).toBe('590402');
    });

    it('pegar 1590402 y pegar 1.590.402 dan lo mismo', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.paste('1590402');
      expect(campo().value).toBe('1.590.402');
      expect(valor()).toBe('1590402');

      await user.clear(campo());
      await user.paste('1.590.402');
      expect(campo().value).toBe('1.590.402');
      expect(valor()).toBe('1590402');
      expect(campo().selectionStart).toBe('1.590.402'.length);
    });

    it('lo pegado se lee como monto: la coma decimal no se vuelve dígitos', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.paste('$ 150.500,50');
      expect(campo().value).toBe('150.501');
      expect(valor()).toBe('150501');
    });

    it('ignora letras y puntos escritos a mano', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.keyboard('12a.3');
      expect(campo().value).toBe('123');
      expect(valor()).toBe('123');
    });

    it('una coma escrita a mano descarta los centavos: nunca multiplica el valor', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.keyboard('1.234,5');
      expect(campo().value).toBe('1.234');
      expect(valor()).toBe('1234');
    });

    it('acepta negativos solo si el campo los permite; si no, el valor es 0', async () => {
      const user = userEvent.setup();
      const { unmount } = render(<Controlado negativos />);
      await user.click(campo());
      await user.keyboard('-63500');
      expect(campo().value).toBe('-63.500');
      expect(valor()).toBe('-63500');
      unmount();

      render(<Controlado />);
      await user.click(campo());
      await user.keyboard('-63500');
      // Se ve el signo, pero el valor es 0: no se invierte en silencio y el formulario no se puede guardar.
      expect(campo().value).toBe('-63.500');
      expect(valor()).toBe('0');
    });

    it('no acepta más de 15 dígitos', async () => {
      const user = userEvent.setup();
      render(<Controlado />);
      await user.click(campo());
      await user.keyboard('1234567890123456');
      expect(valor()).toBe('123456789012345');
    });
  });
});
