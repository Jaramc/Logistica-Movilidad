import { defineConfig, devices } from '@playwright/test';
import { URL_FRONTEND } from './soporte/entorno';

const escritorio = { width: 1440, height: 900 };
const laptop = { width: 1280, height: 720 };

// Las pruebas @api no usan el navegador: basta con correrlas en un proyecto.
const soloEnElPrimero = { grepInvert: /@api/ };

// Cada proyecto guarda sus trazas en su carpeta: npm run e2e corre un proyecto por comando y una
// corrida no debe borrar los resultados de la anterior.
const salida = (nombre: string) => ({ name: nombre, outputDir: `test-results/${nombre}` });

const todos = [
  { ...salida('chromium-escritorio'), use: { ...devices['Desktop Chrome'], viewport: escritorio } },
  { ...salida('chromium-laptop'), use: { ...devices['Desktop Chrome'], viewport: laptop }, ...soloEnElPrimero },
  // Safari: la administración puede usar Mac.
  { ...salida('webkit-escritorio'), use: { ...devices['Desktop Safari'], viewport: escritorio }, ...soloEnElPrimero },
  { ...salida('webkit-laptop'), use: { ...devices['Desktop Safari'], viewport: laptop }, ...soloEnElPrimero },
];

// E2E_NAVEGADORES=chromium (el CI) limita los proyectos a los de ese navegador.
const navegadores = process.env.E2E_NAVEGADORES?.split(',').map((n) => n.trim()).filter(Boolean);

/**
 * Solo contra el entorno local de e2e/levantar.sh (https://localhost:4173). Todas las pruebas
 * comparten una base que cada archivo reinicia: un solo worker y los archivos uno tras otro.
 */
export default defineConfig({
  testDir: './pruebas',
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 120_000,
  expect: { timeout: 10_000 },
  reporter: [['list'], ['html', { open: 'never' }]],
  globalSetup: './soporte/preparacionGlobal.ts',
  use: {
    baseURL: URL_FRONTEND,
    ignoreHTTPSErrors: true, // certificado de desarrollo de .NET
    locale: 'es-CO',
    timezoneId: 'America/Bogota',
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
    // Trazas, capturas y video solo al fallar.
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
  },
  projects: navegadores?.length ? todos.filter((p) => navegadores.some((n) => p.name.startsWith(n))) : todos,
});
