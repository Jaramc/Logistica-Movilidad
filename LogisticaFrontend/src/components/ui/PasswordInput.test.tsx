import { describe, expect, it } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { PasswordInput } from './PasswordInput';

function Formulario() {
  return (
    <form onSubmit={(e) => e.preventDefault()}>
      <PasswordInput label="Contraseña" autoComplete="current-password" name="password" defaultValue="secreta-123" />
      <button type="submit">Entrar</button>
    </form>
  );
}

describe('PasswordInput', () => {
  it('muestra y oculta la contraseña con un botón accesible', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    const campo = screen.getByLabelText('Contraseña');
    expect(campo).toHaveAttribute('type', 'password');

    const boton = screen.getByRole('button', { name: 'Mostrar contraseña' });
    expect(boton).toHaveAttribute('aria-pressed', 'false');
    await user.click(boton);

    expect(campo).toHaveAttribute('type', 'text');
    const ocultar = screen.getByRole('button', { name: 'Ocultar contraseña' });
    expect(ocultar).toHaveAttribute('aria-pressed', 'true');
    await user.click(ocultar);
    expect(campo).toHaveAttribute('type', 'password');
  });

  it('vuelve a ocultarla al enviar el formulario', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    await user.click(screen.getByRole('button', { name: 'Mostrar contraseña' }));
    expect(screen.getByLabelText('Contraseña')).toHaveAttribute('type', 'text');

    fireEvent.submit(screen.getByRole('button', { name: 'Entrar' }).closest('form')!);
    expect(screen.getByLabelText('Contraseña')).toHaveAttribute('type', 'password');
  });

  it('no quita el autocompletado del gestor de contraseñas', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    await user.click(screen.getByRole('button', { name: 'Mostrar contraseña' }));
    const campo = screen.getByLabelText('Contraseña');
    expect(campo).toHaveAttribute('autocomplete', 'current-password');
    expect(campo).toHaveAttribute('name', 'password');
    expect(campo).toHaveValue('secreta-123');
  });
});
