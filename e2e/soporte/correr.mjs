// npm run e2e: una corrida de Playwright por proyecto, una tras otra, sobre el mismo entorno E2E.
// Cada corrida es un comando aparte (ninguno debería pasar de 5 minutos). Si el entorno no está
// levantado, lo levanta una vez al principio y lo apaga al final. Los argumentos extra pasan a
// Playwright (p. ej. npm run e2e -- pruebas/feliz). E2E_NAVEGADORES=chromium limita los proyectos.
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const raiz = join(dirname(fileURLToPath(import.meta.url)), '..');
const proyectos = ['api', 'chromium-escritorio', 'chromium-laptop', 'webkit-escritorio', 'webkit-laptop'];
const navegadores = process.env.E2E_NAVEGADORES?.split(',').map((n) => n.trim()).filter(Boolean);
const elegidos = navegadores?.length
  ? proyectos.filter((p) => (p === 'api' ? navegadores.includes('chromium') : navegadores.some((n) => p.startsWith(n))))
  : proyectos;
const extra = process.argv.slice(2);

const ejecutar = (comando, argumentos) => spawnSync(comando, argumentos, { cwd: raiz, stdio: 'inherit' }).status ?? 1;

const levantado = existsSync(join(raiz, '.estado', 'entorno'));
if (!levantado && ejecutar('bash', [join(raiz, 'levantar.sh')]) !== 0) process.exit(1);

const resultados = [];
try {
  for (const proyecto of elegidos) {
    const inicio = Date.now();
    const codigo = ejecutar('npx', ['playwright', 'test', `--project=${proyecto}`, '--pass-with-no-tests', ...extra]);
    resultados.push({ proyecto, codigo, segundos: Math.round((Date.now() - inicio) / 1000) });
  }
} finally {
  if (!levantado) ejecutar('bash', [join(raiz, 'bajar.sh')]);
}

console.log('\nResumen por proyecto:');
for (const r of resultados) console.log(`  ${r.codigo === 0 ? 'ok   ' : 'FALLÓ'} ${r.proyecto} (${r.segundos} s)`);
process.exit(resultados.every((r) => r.codigo === 0) ? 0 : 1);
