import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, renderHook, screen } from '@testing-library/react';
import { Presencia } from '../components/ui/Presencia';
import { AvisosProvider } from '../components/ui/Avisos';
import { useAvisar } from '../components/ui/avisosContext';
import { useCambios, useConSalida, useNumeroAnimado } from './movimiento';

/** jsdom no trae matchMedia: se simula lo que pidió el usuario. */
const movimiento = (reducido: boolean) => vi.stubGlobal('matchMedia', () => ({ matches: reducido }));

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'requestAnimationFrame', 'cancelAnimationFrame', 'performance'] });
});
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe('Presencia', () => {
  const panel = (texto: string | null) => <Presencia abierto={texto !== null}>{texto && <button>{texto}</button>}</Presencia>;

  it('al cerrar queda inerte un instante, con lo último que mostró, y luego se quita', () => {
    movimiento(false);
    const { rerender } = render(panel('Guardar'));
    rerender(panel(null));
    expect(screen.getByText('Guardar').closest('[inert]')).not.toBeNull();
    act(() => void vi.advanceTimersByTime(150));
    expect(screen.queryByText('Guardar')).toBeNull();
  });

  it('si se vuelve a abrir mientras salía, se queda y se puede usar', () => {
    movimiento(false);
    const { rerender } = render(panel('Guardar'));
    rerender(panel(null));
    rerender(panel('Otro'));
    act(() => void vi.advanceTimersByTime(500));
    expect(screen.getByText('Otro').closest('[inert]')).toBeNull();
  });

  it('reabierto mientras salía, el formulario empieza de nuevo: no conserva lo escrito', () => {
    movimiento(false);
    const formulario = (abierto: boolean) => <Presencia abierto={abierto}>{abierto && <input aria-label="Valor" defaultValue="120000" />}</Presencia>;
    const { rerender } = render(formulario(true));
    fireEvent.change(screen.getByLabelText('Valor'), { target: { value: '100000' } });
    rerender(formulario(false));
    rerender(formulario(true));
    expect(screen.getByLabelText('Valor')).toHaveValue('120000');
  });

  it('con movimiento reducido se quita de una vez', () => {
    movimiento(true);
    const { rerender } = render(panel('Guardar'));
    rerender(panel(null));
    expect(screen.queryByText('Guardar')).toBeNull();
  });
});

describe('useNumeroAnimado', () => {
  it('muestra el valor real al entrar; al cambiar recorre los intermedios y termina exacto', () => {
    movimiento(false);
    const { result, rerender } = renderHook(({ v }) => useNumeroAnimado(v), { initialProps: { v: 1_000 } });
    expect(result.current).toBe(1_000);
    rerender({ v: 121_357 });
    act(() => void vi.advanceTimersByTime(100));
    expect(result.current).toBeGreaterThan(1_000);
    expect(result.current).toBeLessThan(121_357);
    act(() => void vi.advanceTimersByTime(400));
    expect(result.current).toBe(121_357);
  });

  it('con movimiento reducido pasa directo al valor nuevo', () => {
    movimiento(true);
    const { result, rerender } = renderHook(({ v }) => useNumeroAnimado(v), { initialProps: { v: 0 } });
    rerender({ v: 500 });
    expect(result.current).toBe(500);
  });
});

describe('useConSalida', () => {
  const ver = (filas: { item: number; saliendo: boolean }[]) => filas.map((f) => (f.saliendo ? -f.item : f.item));
  const montar = (inicial: number[]) => renderHook(({ items }) => useConSalida(items, (n) => n), { initialProps: { items: inicial } });

  it('la fila que se va sigue en su lugar, marcada, y desaparece', () => {
    movimiento(false);
    const { result, rerender } = montar([1, 2, 3]);
    rerender({ items: [1, 3] });
    expect(ver(result.current)).toEqual([1, -2, 3]);
    act(() => void vi.advanceTimersByTime(150));
    expect(ver(result.current)).toEqual([1, 3]);
  });

  it('al cambiar de filtro o con movimiento reducido no deja filas viejas', () => {
    movimiento(false);
    const filtro = montar([1, 2, 3, 4]);
    filtro.rerender({ items: [9] });
    expect(ver(filtro.result.current)).toEqual([9]);
    movimiento(true);
    const reducido = montar([1, 2]);
    reducido.rerender({ items: [1] });
    expect(ver(reducido.result.current)).toEqual([1]);
  });

  it('una fila que vuelve mientras salía aparece una sola vez', () => {
    movimiento(false);
    const { result, rerender } = montar([1, 2]);
    rerender({ items: [1] });
    rerender({ items: [1, 2] });
    expect(ver(result.current)).toEqual([1, 2]);
  });
});

it('useCambios cuenta los cambios, no las veces que se dibuja', () => {
  const { result, rerender } = renderHook(({ v }) => useCambios(v), { initialProps: { v: 'Rojo' } });
  rerender({ v: 'Rojo' });
  expect(result.current).toBe(0);
  rerender({ v: 'Verde' });
  expect(result.current).toBe(1);
});

it('el aviso se anuncia, no recibe clics y se va solo', () => {
  movimiento(false);
  const Boton = () => {
    const avisar = useAvisar();
    return <button onClick={() => avisar('Guardado')}>Guardar</button>;
  };
  render(<AvisosProvider><Boton /></AvisosProvider>);
  fireEvent.click(screen.getByRole('button', { name: 'Guardar' }));
  const region = screen.getByRole('status', { name: 'Avisos' });
  expect(region).toHaveTextContent('Guardado');
  expect(region).toHaveClass('pointer-events-none');
  act(() => void vi.advanceTimersByTime(4_200));
  expect(region).toBeEmptyDOMElement();
});
