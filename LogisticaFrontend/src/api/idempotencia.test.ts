import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { registrarAjuste, registrarPago, registrarSaldoInicial } from '../features/conductores/conductoresApi';
import { justificarSinSoporte } from '../features/viajes/conciliacionApi';
import { registrarTraslado } from '../features/viajes/viajesApi';
import { ENCABEZADO_IDEMPOTENCIA, useClaveIdempotencia } from './idempotencia';

describe('useClaveIdempotencia (H39)', () => {
  it('conserva la clave en los reintentos del mismo formulario y la cambia al renovar', () => {
    const { result, rerender } = renderHook(() => useClaveIdempotencia());
    const primera = result.current[0];
    expect(primera).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    rerender();
    expect(result.current[0]).toBe(primera);
    act(() => result.current[1]());
    expect(result.current[0]).not.toBe(primera);
  });

  it('cada formulario que se abre tiene su propia clave', () => {
    const a = renderHook(() => useClaveIdempotencia());
    const b = renderHook(() => useClaveIdempotencia());
    expect(a.result.current[0]).not.toBe(b.result.current[0]);
  });
});

describe('envíos con Idempotency-Key (H39)', () => {
  const originalFetch = globalThis.fetch;

  afterEach(() => {
    globalThis.fetch = originalFetch;
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
    vi.restoreAllMocks();
  });

  it.each([
    ['traslado', () => registrarTraslado(1, { fecha: '2026-11-02', valor: 1_000, medio: 'Transferencia' }, 'clave-1')],
    ['pago', () => registrarPago(1, { tipo: 'PagoEmpresa', valor: 1_000, fecha: '2026-11-02' }, 'clave-1')],
    ['ajuste', () => registrarAjuste(1, { valor: 1_000, justificacion: 'x' }, 'clave-1')],
    ['saldo inicial', () => registrarSaldoInicial(1, { valor: 1_000, fechaCorte: '2026-11-01', justificacion: 'x' }, 'clave-1')],
    ['justificación', () => justificarSinSoporte(1, { categoria: 'PEAJES', valor: 1_000, texto: 'x' }, 'clave-1')],
  ])('%s manda la clave del formulario', async (_nombre, enviar) => {
    document.cookie = 'XSRF-TOKEN=token; path=/';
    const fetchMock = vi.fn().mockResolvedValue({
      ok: true, status: 201, headers: new Headers({ 'content-type': 'application/json' }), json: async () => ({}),
    });
    globalThis.fetch = fetchMock;

    await enviar();

    const [, init] = fetchMock.mock.calls[0]!;
    expect((init.headers as Headers).get(ENCABEZADO_IDEMPOTENCIA)).toBe('clave-1');
  });
});
