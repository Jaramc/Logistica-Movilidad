import { sesionApi, viajeDeApp } from '../../soporte/escenarios';
import { test, expect } from '../../soporte/fixtures';
import { ApiPanel, abrirDetalleViaje, fila, irA, pestana } from '../../soporte/panel';

/** Bloque 6: montos, fechas, placas y textos raros escritos en los formularios del panel. */

test.use({ rol: 'administrador', semillaPorPrueba: true });

const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

test('montos escritos en el campo de dinero: separadores mezclados, negativos y cero', async ({ page, api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  const { viajeId } = await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  const panel = new ApiPanel(page, guardias);
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  const escribir = async (texto: string) => {
    const campo = page.getByLabel('Valor');
    await campo.click();
    await expect(campo).toHaveValue(/^[\d.,-]*$/);
    await campo.press('ControlOrMeta+a');
    await campo.pressSequentially(texto);
    await campo.blur();
  };
  const guardar = page.getByRole('button', { name: 'Guardar traslado' });
  // Pesos sin decimales: los puntos son de miles y una coma descarta los centavos (nunca los vuelve dígitos).
  for (const [texto, valor] of [['1.234,5', 1234], ['1234567', 1_234_567], ['1.500.000', 1_500_000], ['1234,56', 1234]] as const) {
    const antes = (await panel.json(`/api/viajes/${viajeId}`)).traslados.length as number;
    await page.getByRole('button', { name: 'Registrar traslado' }).click();
    await escribir(texto);
    await guardar.click();
    await expect(guardar, texto).toBeHidden();
    const traslados = (await panel.json(`/api/viajes/${viajeId}`)).traslados as { id: number; valor: number }[];
    expect(traslados.length).toBe(antes + 1);
    expect(traslados.sort((a, b) => a.id - b.id).at(-1)!.valor, texto).toBe(valor);
  }
  await page.getByRole('button', { name: 'Registrar traslado' }).click();
  for (const texto of ['0', '-5000', 'abc', '   ']) {
    await escribir(texto);
    await expect(guardar, texto).toBeDisabled();
  }
  // Más allá del tope (y de decimal(14,2)): el servidor lo rechaza y el panel lo dice.
  await escribir('99999999999999');
  await guardar.click();
  await expect(page.locator('main').getByRole('alert').first()).toContainText(/20[.,]000[.,]000|entre|hasta/);
  expect((await panel.json(`/api/viajes/${viajeId}`)).traslados).toHaveLength(4);
  await admin.cerrar();
});

test('H27 · un monto con letras no se convierte en otro monto', async ({ page, api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  await viajeDeApp(conductor(1), api, admin, { placa: 'EEA101' });
  await admin.cerrar();
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await page.getByRole('button', { name: 'Registrar traslado' }).click();
  const campo = page.getByLabel('Valor');
  await campo.click();
  await campo.pressSequentially('1e309');
  await campo.blur();
  test.fail(marcarHallazgo, 'H27: "1e309" queda como $ 1.309: las letras se quitan y se usan los dígitos que quedan.');
  expect((await campo.inputValue()).replace(/\D/g, '')).not.toBe('1309');
});

test('H23 · el revisor ve el manifiesto, la nota y el vendedor que escribió el conductor', async ({ page, api, usuario, guardias, conductor }) => {
  const admin = await sesionApi(guardias, usuario('administrador', 1), api);
  const c = conductor(1);
  await c.crearPerfil();
  const viaje = await c.abrirViaje({ placa: 'EEA101', manifiesto: 'MAN-H23' });
  await c.subirSoporte({ viaje, tipo: 'ReciboInformal', valor: 30_000, categoria: 'OTROS', archivo: 'recibo_01.jpg', nota: 'Nota H23', nombreVendedor: 'VENDEDOR H23' });
  await api.sincronizar();
  await admin.cerrar();
  await page.goto('/');
  await abrirDetalleViaje(page, 'EEA101');
  await expect(page.getByRole('heading', { name: 'Traslados' })).toBeVisible();
  const resumen = await page.locator('main').innerText();
  await pestana(page, 'Soportes');
  await expect(page.getByTestId('totales-soportes')).toBeVisible();
  const todo = resumen + (await page.locator('main').innerText());
  test.fail(marcarHallazgo, 'H23: la API los devuelve, pero el panel no los muestra.');
  expect(['MAN-H23', 'Nota H23', 'VENDEDOR H23'].filter((t) => !todo.includes(t))).toEqual([]);
});

test('textos raros y datos inválidos en los formularios: mensaje claro y nada a medias', async ({ page, guardias }) => {
  const panel = new ApiPanel(page, guardias);
  await page.goto('/');
  await irA(page, 'Conductores');
  const antes = ((await panel.json('/api/conductores')) as unknown[]).length;
  const nombre = page.getByLabel('Nombre completo');
  const cedula = page.getByLabel('Cédula');
  const crear = page.getByRole('button', { name: 'Crear conductor' });
  await nombre.fill('A'.repeat(10_000));
  expect((await nombre.inputValue()).length).toBe(150); // maxLength
  await nombre.fill('   ');
  await cedula.fill('900111222');
  await crear.click();
  await expect(page.locator('main').getByRole('alert').first()).toContainText(/nombre/i);
  expect(((await panel.json('/api/conductores')) as unknown[]).length).toBe(antes);

  const raro = 'ÑANDÚ 🚛 \'; DROP TABLE viajes; --';
  await nombre.fill(raro);
  await cedula.fill('900111222');
  await crear.click();
  await expect(fila(page, raro)).toBeVisible();

  // Vehículo: en minúsculas y con espacio se guarda normalizado; con formato inválido se explica.
  await irA(page, 'Vehículos');
  await page.getByLabel('Placa').fill('fzz 321');
  await page.getByRole('button', { name: 'Crear vehículo' }).click();
  await expect(fila(page, 'FZZ321')).toBeVisible();
  await page.getByLabel('Placa').fill('12AB');
  await page.getByRole('button', { name: 'Crear vehículo' }).click();
  await expect(page.locator('main').getByRole('alert').first()).toContainText(/3 letras y 3 números/);
});
