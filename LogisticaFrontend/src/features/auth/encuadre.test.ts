import { describe, expect, it } from 'vitest';
import { acercar, ajustar, INICIAL, rectangulo, ZOOM_MAXIMO, zoomMinimo } from './encuadre';

const apaisada = { ancho: 800, alto: 400 };

describe('Encuadre de la foto de perfil', () => {
  it('empieza llenando el cuadrado y centrada, como la recortaba el servidor', () => {
    expect(rectangulo(apaisada, INICIAL, 100)).toEqual({ x: -50, y: 0, ancho: 200, alto: 100 });
  });

  it('al alejar del todo se ve la foto completa y centrada', () => {
    const e = acercar(apaisada, { zoom: 1, x: 0.5, y: 0 }, 0);
    expect(e).toEqual({ zoom: zoomMinimo(apaisada), x: 0, y: 0 });
    expect(rectangulo(apaisada, e, 100)).toEqual({ x: 0, y: 25, ancho: 100, alto: 50 });
  });

  it('no deja sacar la foto del cuadrado ni pasar del zoom máximo', () => {
    expect(ajustar(apaisada, { zoom: 1, x: 9, y: 9 })).toEqual({ zoom: 1, x: 0.5, y: 0 });
    expect(acercar(apaisada, INICIAL, 99).zoom).toBe(ZOOM_MAXIMO);
  });

  it('al acercar, lo que está en el centro sigue en el centro', () => {
    expect(acercar(apaisada, { zoom: 1, x: 0.25, y: 0 }, 2)).toEqual({ zoom: 2, x: 0.5, y: 0 });
  });
});
