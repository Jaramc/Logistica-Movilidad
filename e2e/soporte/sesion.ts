import { expect, type Page } from '@playwright/test';
import type { ApiE2E, UsuarioSembrado } from './apiE2E';
import { codigoTotp } from './totp';

/** Inicia sesión por la interfaz: correo y contraseña, luego el código TOTP calculado en la prueba. */
export async function iniciarSesionPorInterfaz(pagina: Page, usuario: UsuarioSembrado, api: ApiE2E): Promise<void> {
  await pagina.goto('/');
  await pagina.getByLabel('Correo').fill(usuario.email);
  await pagina.getByLabel(/^Contraseña/).fill(usuario.password);
  await pagina.getByRole('button', { name: 'Continuar' }).click();

  await expect(pagina.getByText('Verificación en dos pasos')).toBeVisible();
  await pagina.getByLabel('Código de 6 dígitos').fill(await codigoTotp(usuario.claveTotp, api));
  await pagina.getByRole('button', { name: 'Verificar' }).click();

  await expect(pagina.getByRole('button', { name: 'Cerrar sesión' })).toBeVisible();
  await expect(pagina.getByText(usuario.nombre)).toBeVisible();
}
