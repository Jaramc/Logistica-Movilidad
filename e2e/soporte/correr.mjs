// npm run e2e: una corrida de Playwright por proyecto, una tras otra, sobre el mismo entorno E2E.
// Cada corrida es un comando aparte (ninguno debe pasar de 5 minutos). WebKit es más lento: cada tamaño va
// en dos partes (--shard, por archivos). En macOS, todas las corridas van con caffeinate -dis (pantalla,
// reposo por inactividad y reposo del sistema con cargador): si el Mac se suspende, el navegador pierde la
// red (net::ERR_NETWORK_IO_SUSPENDED) y la corrida se cuelga. Cerrar la tapa lo duerme igual.
// Si el entorno no está levantado, lo levanta una vez al principio y lo apaga al final.
// Los argumentos extra pasan a Playwright (p. ej. npm run e2e -- pruebas/feliz).
// --solo=webkit-laptop o --solo=webkit-laptop:2 corre un proyecto o una de sus partes.
// E2E_NAVEGADORES=chromium limita los proyectos.
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const PARTES_WEBKIT = 2;
const raiz = join(dirname(fileURLToPath(import.meta.url)), '..');
const proyectos = ['api', 'chromium-escritorio', 'chromium-laptop', 'webkit-escritorio', 'webkit-laptop', 'chromium-pixel7', 'webkit-iphone14'];
const navegadores = process.env.E2E_NAVEGADORES?.split(',').map((n) => n.trim()).filter(Boolean);
const elegidos = navegadores?.length
  ? proyectos.filter((p) => (p === 'api' ? navegadores.includes('chromium') : navegadores.some((n) => p.startsWith(n))))
  : proyectos;
const argumentos = process.argv.slice(2);
const solo = argumentos.find((a) => a.startsWith('--solo='))?.slice('--solo='.length);
const extra = argumentos.filter((a) => !a.startsWith('--solo='));

const corridas = elegidos
  .flatMap((proyecto) => ['webkit-escritorio', 'webkit-laptop'].includes(proyecto)
    ? Array.from({ length: PARTES_WEBKIT }, (_, i) => ({ proyecto, parte: i + 1, nombre: `${proyecto}:${i + 1}` }))
    : [{ proyecto, nombre: proyecto }])
  .filter((c) => !solo || solo === c.nombre || solo === c.proyecto);
if (corridas.length === 0) {
  console.error(`No hay ninguna corrida para --solo=${solo}.`);
  process.exit(2);
}

const ejecutar = (comando, args) => spawnSync(comando, args, { cwd: raiz, stdio: 'inherit' }).status ?? 1;

const levantado = existsSync(join(raiz, '.estado', 'entorno'));
if (!levantado && ejecutar('bash', [join(raiz, 'levantar.sh')]) !== 0) process.exit(1);

const resultados = [];
try {
  for (const { proyecto, parte, nombre } of corridas) {
    const inicio = Date.now();
    const comando = ['npx', 'playwright', 'test', `--project=${proyecto}`, '--pass-with-no-tests', ...extra];
    // Playwright vacía la carpeta de resultados al empezar: cada parte usa la suya.
    if (parte) comando.push(`--shard=${parte}/${PARTES_WEBKIT}`, `--output=test-results/${proyecto}-${parte}`);
    if (process.platform === 'darwin') comando.unshift('caffeinate', '-dis');
    const codigo = ejecutar(comando[0], comando.slice(1));
    resultados.push({ proyecto: nombre, codigo, segundos: Math.round((Date.now() - inicio) / 1000) });
  }
} finally {
  if (!levantado) ejecutar('bash', [join(raiz, 'bajar.sh')]);
}

console.log('\nResumen por proyecto:');
for (const r of resultados) console.log(`  ${r.codigo === 0 ? 'ok   ' : 'FALLÓ'} ${r.proyecto} (${r.segundos} s)`);
process.exit(resultados.every((r) => r.codigo === 0) ? 0 : 1);
