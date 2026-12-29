import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Input } from '../components/ui/Input';
import { PasswordInput } from '../components/ui/PasswordInput';
import { activarMayusculas, aMayusculas } from './mayusculas';

let desactivar: () => void;
beforeEach(() => { desactivar = activarMayusculas(); });
afterEach(() => desactivar());

function Formulario() {
  const [v, setV] = useState({ nombre: '', nota: '', correo: '', clave: '', id: '' });
  const cambiar = (campo: keyof typeof v) => (e: { target: { value: string } }) => setV((a) => ({ ...a, [campo]: e.target.value }));
  return (
    <>
      <Input label="Nombre" value={v.nombre} onChange={cambiar('nombre')} />
      <textarea aria-label="Nota" value={v.nota} onChange={cambiar('nota')} />
      <Input label="Correo" type="email" value={v.correo} onChange={cambiar('correo')} />
      <PasswordInput label="Clave" value={v.clave} onChange={cambiar('clave')} />
      <Input label="Id" data-sin-mayusculas value={v.id} onChange={cambiar('id')} />
      <output>{JSON.stringify(v)}</output>
    </>
  );
}
const guardado = () => JSON.parse(screen.getByRole('status').textContent!) as Record<string, string>;

describe('Texto en mayúscula', () => {
  it('lo que se escribe queda en mayúscula en la pantalla y en lo que se guarda, con tildes y eñes', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    await user.type(screen.getByLabelText('Nombre'), 'José Muñoz 12');
    await user.type(screen.getByLabelText('Nota'), 'peaje de bogotá');
    expect(screen.getByLabelText('Nombre')).toHaveValue('JOSÉ MUÑOZ 12');
    expect(guardado()).toMatchObject({ nombre: 'JOSÉ MUÑOZ 12', nota: 'PEAJE DE BOGOTÁ' });
  });

  it('también lo que se pega', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    await user.click(screen.getByLabelText('Nombre'));
    await user.paste('ana gómez');
    expect(guardado().nombre).toBe('ANA GÓMEZ');
  });

  it('no toca contraseñas (ni al mostrarlas), correos ni los campos marcados', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    await user.type(screen.getByLabelText('Clave'), 'oculta');
    await user.click(screen.getByRole('button', { name: 'Mostrar contraseña' }));
    await user.type(screen.getByLabelText('Clave'), 'Visible');
    await user.type(screen.getByLabelText('Correo'), 'ana@ejemplo.com');
    await user.type(screen.getByLabelText('Id'), 'abc-1');
    expect(guardado()).toMatchObject({ clave: 'ocultaVisible', correo: 'ana@ejemplo.com', id: 'abc-1' });
  });

  it('al corregir en la mitad, el cursor no salta al final', async () => {
    const user = userEvent.setup();
    render(<Formulario />);
    const nombre = screen.getByLabelText<HTMLInputElement>('Nombre');
    await user.type(nombre, 'ANA PEREZ');
    await user.type(nombre, 'xy', { initialSelectionStart: 3, initialSelectionEnd: 3 });
    expect(nombre).toHaveValue('ANAXY PEREZ');
    expect(nombre.selectionStart).toBe(5);
  });

  it('mientras se compone una tilde no se toca el campo; al terminar, sí', () => {
    render(<Formulario />);
    const nombre = screen.getByLabelText('Nombre');
    fireEvent.input(nombre, { target: { value: 'é' }, isComposing: true });
    expect(nombre).toHaveValue('é');
    fireEvent.compositionEnd(nombre);
    expect(guardado().nombre).toBe('É');
  });

  it('una letra cuya mayúscula ocupa más se deja igual', () => expect(aMayusculas('groß')).toBe('GROß'));
});
