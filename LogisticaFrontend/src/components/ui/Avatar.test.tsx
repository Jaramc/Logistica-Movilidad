import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { Avatar } from './Avatar';

describe('Avatar', () => {
  it.each([
    ['Ana Gómez', 'AG'],
    ['  ángela   maría ruiz ', 'ÁM'],
    ['Ximena', 'X'],
    ['', '?'],
  ])('sin foto muestra las iniciales de "%s"', (nombre, iniciales) => {
    render(<Avatar usuarioId="u1" nombre={nombre} />);
    expect(screen.getByTestId('avatar-iniciales')).toHaveTextContent(iniciales);
  });

  it('el color sale del nombre: el mismo nombre, el mismo color', () => {
    const color = (nombre: string) => {
      const { unmount } = render(<Avatar usuarioId="u1" nombre={nombre} />);
      const clase = [...screen.getByTestId('avatar-iniciales').classList].find((c) => /^bg-/.test(c));
      unmount();
      return clase;
    };
    expect(color('Ana Gómez')).toBe(color('Ana Gómez'));
    expect(new Set(['Ana Gómez', 'Luis Pérez', 'Marta Ruiz', 'Juan Díaz', 'Eva Mora', 'Iván León'].map(color)).size).toBeGreaterThan(2);
  });

  it('con foto la pide a la API con su versión; si falla, vuelve a las iniciales', () => {
    render(<Avatar usuarioId="u1" nombre="Ana Gómez" foto="abc123" etiqueta="Foto de Ana" />);
    const foto = screen.getByRole('img', { name: 'Foto de Ana' });
    expect(foto).toHaveAttribute('src', '/api/usuarios/u1/foto?v=abc123');
    fireEvent.error(foto);
    expect(screen.getByTestId('avatar-iniciales')).toHaveTextContent('AG');
  });
});
