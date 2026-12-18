import { sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { ApiPanel } from '../../soporte/panel';

/**
 * Movi, el asistente. En el entorno E2E el backend usa un modelo fijo (ModeloMoviE2E), nunca Gemini:
 * la prueba recorre la interfaz real, las herramientas reales y el endpoint real de crear viajes.
 */
test.use({ rol: 'administrador', semillaPorPrueba: true });

test('Movi se transforma, responde sobre un viaje y crea otro solo cuando se confirma', async ({ page, api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  await admin.cerrar();
  const panel = new ApiPanel(page, guardias);

  await page.goto('/');
  const boton = page.getByRole('button', { name: 'Abrir Movi, el asistente' });
  await expect(boton).toHaveAttribute('data-fase', 'camion');
  await boton.click();
  await expect(boton).toHaveAttribute('data-fase', 'transformando');
  const chat = page.getByRole('dialog', { name: 'Movi' });
  await expect(chat).toBeVisible();
  await expect(page.getByRole('button', { name: 'Cerrar Movi' })).toHaveAttribute('data-fase', 'robot');

  const mensaje = chat.getByLabel('Mensaje para Movi');
  await mensaje.fill('¿Cómo va el viaje de la placa EEA101?');
  await mensaje.press('Enter');
  await expect(chat).toContainText(`El viaje #${viajeId} de la placa EEA101 va de`);

  const codigo = conductor(2).datos.codigo;
  await mensaje.fill(`Crea un viaje: conductor ${codigo}, placa EEA102, de Bogotá a Cali, cliente Cliente Demo, flete 2.500.000`);
  await mensaje.press('Enter');
  const propuesta = chat.getByRole('article', { name: 'Propuesta: Crear viaje' });
  await expect(propuesta).toContainText('Ruta: Bogotá → Cali');
  await expect(propuesta).toContainText('Flete: $ 2.500.000');

  // Sin confirmar, no hay viaje.
  expect((await panel.json('/api/viajes?pagina=1&tamano=20&placa=EEA102')).items).toHaveLength(0);

  await propuesta.getByRole('button', { name: 'Confirmar' }).click();
  await expect(chat).toContainText(/Viaje #\d+ creado/);
  const creados = (await panel.json('/api/viajes?pagina=1&tamano=20&placa=EEA102')).items as { origen: string; destino: string; cliente: string; flete: number }[];
  expect(creados).toHaveLength(1);
  expect(creados[0]).toMatchObject({ origen: 'Bogotá', destino: 'Cali', cliente: 'Cliente Demo', flete: 2_500_000 });

  // Queda auditado como hecho por la persona, con ayuda de Movi.
  const auditoria = await panel.json('/api/auditoria?pagina=1&tamano=5&accion=ViajeAbierto');
  expect(JSON.stringify(auditoria.items[0])).toContain('Movi');

  await page.keyboard.press('Escape');
  await expect(chat).toBeHidden();
  await expect(boton).toHaveAttribute('data-fase', /volviendo|camion/);
  await expect(boton).toHaveAttribute('data-fase', 'camion');
});
