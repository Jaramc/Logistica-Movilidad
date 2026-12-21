import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { MoneyInput } from '../components/ui/MoneyInput';
import { leerRuta, urlDe } from './ruta';
import { requisitosClave } from './pantallas/requisitosClave';
import { problemaDeFoto } from './pantallas/datosEnvios';

describe('rutas de la app del conductor', () => {
  it('lee cada pantalla y rechaza lo demás', () => {
    expect(leerRuta('/conductor/')).toEqual({ nombre: 'inicio' });
    expect(leerRuta('/conductor/viajes/12')).toEqual({ nombre: 'viaje', id: 12 });
    expect(leerRuta('/conductor/viajes/12/gasto')).toEqual({ nombre: 'gasto', viajeId: 12 });
    expect(leerRuta('/conductor/viajes/abc')).toEqual({ nombre: 'no-encontrado' });
    expect(leerRuta('/conductor/usuarios')).toEqual({ nombre: 'no-encontrado' });
    expect(urlDe({ nombre: 'gasto', viajeId: 12 })).toBe('/conductor/viajes/12/gasto');
  });
});

describe('requisitos de la clave', () => {
  const cumple = (clave: string) => requisitosClave(clave, '1023456789', 'JUANA PÉREZ GÓMEZ').map((r) => r.cumple);

  it('se marcan mientras escribe', () => {
    expect(cumple('')).toEqual([false, false, false, false]);
    expect(cumple('mula roja 2024')).toEqual([true, true, true, true]);
    expect(cumple('x1023456789y')).toEqual([true, false, false, true]);
    expect(cumple('perez de la via')).toEqual([true, true, true, false]);
  });
});

describe('fotos', () => {
  it('el HEIC del iPhone se rechaza con lo que hay que hacer', () => {
    const heic = new File([new Uint8Array(10)], 'IMG_0001.HEIC', { type: 'image/heic' });
    expect(problemaDeFoto(heic)).toMatch(/HEIC/);
    expect(problemaDeFoto(new File([new Uint8Array(10)], 'foto.jpg', { type: 'image/jpeg' }))).toBeNull();
    expect(problemaDeFoto(new File([new Uint8Array(10)], 'factura.pdf', { type: 'application/pdf' }))).toMatch(/Solo se reciben fotos/);
  });
});

describe('valor en pesos', () => {
  function Campo() {
    const [valor, setValor] = useState(0);
    return (
      <>
        <MoneyInput label="Valor" value={valor} onChange={setValor} inputMode="numeric" />
        <output>{valor}</output>
      </>
    );
  }

  it('pone los puntos de miles mientras escribe y manda el número limpio', async () => {
    render(<Campo />);
    const campo = screen.getByLabelText('Valor');
    await userEvent.click(campo);
    await userEvent.keyboard('1590');
    expect(campo).toHaveValue('1.590');
    await userEvent.keyboard('402');
    expect(campo).toHaveValue('1.590.402');
    expect(screen.getByRole('status')).toHaveTextContent('1590402');
  });
});
