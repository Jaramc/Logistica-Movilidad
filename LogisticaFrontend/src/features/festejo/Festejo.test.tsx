import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { Festejo } from './Festejo';
import { estaEnTemporada, hayInicioDeSesionReciente, marcarInicioDeSesion, olvidarInicioDeSesion } from './temporada';

describe('estaEnTemporada', () => {
  const dia = (mes: number, d: number) => new Date(2026, mes - 1, d, 12);

  it('del 1 de diciembre al 6 de enero, cruzando el año', () => {
    expect(estaEnTemporada(dia(11, 30))).toBe(false);
    expect(estaEnTemporada(dia(12, 1))).toBe(true);
    expect(estaEnTemporada(dia(12, 24))).toBe(true);
    expect(estaEnTemporada(dia(1, 6))).toBe(true);
    expect(estaEnTemporada(dia(1, 7))).toBe(false);
    expect(estaEnTemporada(dia(7, 15))).toBe(false);
  });

  it('las fechas se pueden configurar, y un valor inválido lo apaga', () => {
    expect(estaEnTemporada(dia(12, 20), '12-15', '12-31')).toBe(true);
    expect(estaEnTemporada(dia(12, 10), '12-15', '12-31')).toBe(false);
    expect(estaEnTemporada(dia(12, 20), 'apagado', '01-06')).toBe(false);
  });

  it('la marca de inicio de sesión sirve una vez', () => {
    marcarInicioDeSesion();
    expect(hayInicioDeSesionReciente()).toBe(true);
    olvidarInicioDeSesion();
    expect(hayInicioDeSesionReciente()).toBe(false);
  });
});

describe('Festejo', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  const conMovimiento = (reducir: boolean) =>
    vi.stubGlobal('matchMedia', (q: string) => ({ matches: reducir && q.includes('reduce'), media: q, addEventListener() {}, removeEventListener() {} }));

  it('muestra nieve, luces y el mensaje, y se va solo a los 3 segundos', () => {
    vi.useFakeTimers();
    conMovimiento(false);
    const onCerrar = vi.fn();
    const { container } = render(<Festejo onCerrar={onCerrar} />);
    expect(screen.getByText('¡Felices fiestas!')).toBeInTheDocument();
    expect(container.querySelectorAll('.festejo-copo').length).toBeGreaterThan(0);
    expect(container.querySelectorAll('.festejo-bombillo').length).toBeGreaterThan(0);
    act(() => vi.advanceTimersByTime(2999));
    expect(onCerrar).not.toHaveBeenCalled();
    act(() => vi.advanceTimersByTime(1));
    expect(onCerrar).toHaveBeenCalledTimes(1);
  });

  it('se cierra con un clic o con Esc', () => {
    conMovimiento(false);
    const onCerrar = vi.fn();
    render(<Festejo onCerrar={onCerrar} />);
    fireEvent.click(screen.getByRole('button', { name: /Felices fiestas/ }));
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(onCerrar).toHaveBeenCalledTimes(2);
  });

  it('con "reducir movimiento" solo muestra el mensaje', () => {
    conMovimiento(true);
    const { container } = render(<Festejo onCerrar={vi.fn()} />);
    expect(screen.getByText('¡Felices fiestas!')).toBeInTheDocument();
    expect(container.querySelector('.festejo-copo')).toBeNull();
    expect(container.querySelector('.festejo-bombillo')).toBeNull();
  });

  it('la nieve y las luces no tapan el panel: no reciben clics ni se anuncian', () => {
    conMovimiento(false);
    const { container } = render(<Festejo onCerrar={vi.fn()} />);
    expect(container.querySelector('.festejo-nieve')).toHaveAttribute('aria-hidden', 'true');
    expect(container.querySelector('.festejo-luces')).toHaveAttribute('aria-hidden', 'true');
  });
});
