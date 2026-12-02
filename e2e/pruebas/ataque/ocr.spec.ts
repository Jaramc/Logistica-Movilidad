import { test, expect } from '../../soporte/fixtures';
import { ClienteHttp } from '../../soporte/clienteHttp';
import { codigoTotp } from '../../soporte/totp';

/** E2E_VER_HALLAZGOS=1 quita los test.fail() para ver por qué falla cada hallazgo. */
const marcarHallazgo = !process.env.E2E_VER_HALLAZGOS;

test('H11 · una imagen que Azure rechaza responde 422 con un mensaje claro, no 502', { tag: '@api' }, async ({ api, usuario, guardias }) => {
  // H11: GlobalExceptionHandler convierte toda RequestFailedException de Azure en 502 "Servicio externo no
  // disponible… Intente de nuevo más tarde", también cuando Azure rechaza el documento (4xx distinto de
  // 429): reintentar no lo arregla. El falso de Azure responde 400 a un archivo que no reconoce.
  test.fail(marcarHallazgo, 'H11: responde 502 y pide reintentar.');
  const admin = usuario('administrador');
  const cliente = await ClienteHttp.crear(guardias);
  await cliente.login(admin.email, admin.password);
  await cliente.login2fa(await codigoTotp(admin.claveTotp, api));
  await cliente.get('/api/auth/antiforgery');

  const r = await cliente.http.post('/api/Planillas/extraer', {
    multipart: { file: { name: 'planilla.jpg', mimeType: 'image/jpeg', buffer: await api.archivo('desconocido_01.jpg') } },
    headers: { 'X-XSRF-TOKEN': (await cliente.cookie('XSRF-TOKEN'))! },
  });
  guardias.registrarRespuesta('POST', r.url(), r.status());
  expect(r.status(), await r.text()).toBe(422);
  expect(await r.text()).not.toMatch(/más tarde/);
});
