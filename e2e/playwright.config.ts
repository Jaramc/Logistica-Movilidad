import { defineConfig, devices } from '@playwright/test';
import { URL_FRONTEND } from './soporte/entorno';

const escritorio = { width: 1440, height: 900 };
const laptop = { width: 1280, height: 720 };

// Las pruebas @api no usan el navegador: corren una vez, en su propio proyecto ("api", con Chromium),
// y los proyectos de navegador las excluyen. Las @conductor son de la app del conductor (/conductor/): corren solo
// en los proyectos de celular, y los de escritorio las excluyen.
const sinApi = { grepInvert: /@api|@conductor/ };
const soloConductor = { grep: /@conductor/ };

// Cada proyecto guarda sus trazas en su carpeta: npm run e2e corre un proyecto por comando y una
// corrida no debe borrar los resultados de la anterior.
const salida = (nombre: string) => ({ name: nombre, outputDir: `test-results/${nombre}` });

const todos = [
  { ...salida('api'), use: { ...devices['Desktop Chrome'], viewport: escritorio }, grep: /@api/ },
  { ...salida('chromium-escritorio'), use: { ...devices['Desktop Chrome'], viewport: escritorio }, ...sinApi },
  { ...salida('chromium-laptop'), use: { ...devices['Desktop Chrome'], viewport: laptop }, ...sinApi },
  // Safari: la administración puede usar Mac.
  { ...salida('webkit-escritorio'), use: { ...devices['Desktop Safari'], viewport: escritorio }, ...sinApi },
  { ...salida('webkit-laptop'), use: { ...devices['Desktop Safari'], viewport: laptop }, ...sinApi },
  // Celulares: la app de los conductores (Android con Chrome y iPhone con Safari).
  { ...salida('chromium-pixel7'), use: { ...devices['Pixel 7'] }, ...soloConductor },
  { ...salida('webkit-iphone14'), use: { ...devices['iPhone 14'] }, ...soloConductor },
];

// E2E_NAVEGADORES=chromium (el CI) limita los proyectos a los de ese navegador (el de api usa Chromium).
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
  // En este equipo ninguna corrida debe pasar de 5 minutos: se corta a los 4,5. El runner del CI es más
  // lento y el job ya tiene su límite de 20 minutos.
  globalTimeout: process.env.CI ? 720_000 : 270_000,
  expect: { timeout: 10_000 },
  reporter: [['list'], ['html', { open: 'never' }]],
  globalSetup: './soporte/preparacionGlobal.ts',
  use: {
    baseURL: URL_FRONTEND,
    ignoreHTTPSErrors: true, // certificado autofirmado de levantar.sh
    locale: 'es-CO',
    timezoneId: 'America/Bogota',
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
    // Trazas, capturas y video solo al fallar.
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
  },
  projects: navegadores?.length
    ? todos.filter((p) => p.name === 'api' ? navegadores.includes('chromium') : navegadores.some((n) => p.name.startsWith(n)))
    : todos,
});
