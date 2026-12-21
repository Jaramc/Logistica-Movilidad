/// <reference types="vitest/config" />
import { readFileSync } from 'node:fs'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { VitePWA } from 'vite-plugin-pwa'

// Mismo origen: el navegador solo habla con Vite y Vite reenvía /api al backend, igual que hará
// Caddy en producción. En preview (E2E), xfwd agrega X-Forwarded-For/Proto como Caddy: el backend
// corre en http detrás del proxy y confía en esos encabezados solo desde loopback.
const proxyApi = (xfwd: boolean) => ({
  '/api': {
    target: process.env.VITE_PROXY_TARGET ?? 'https://localhost:7216',
    secure: false, // el certificado de desarrollo de .NET es autofirmado
    changeOrigin: false,
    xfwd,
  },
})

// Pruebas E2E (e2e/levantar.sh): `vite preview` del build en HTTPS con el certificado autofirmado
// de cada corrida. Las cookies __Host- exigen HTTPS (WebKit no las acepta en http://localhost).
const httpsPreview =
  process.env.E2E_TLS_CERT && process.env.E2E_TLS_KEY
    ? { cert: readFileSync(process.env.E2E_TLS_CERT), key: readFileSync(process.env.E2E_TLS_KEY) }
    : undefined

// App del conductor (/conductor/) instalable. El service worker solo controla /conductor/ y solo guarda en caché los
// archivos de la app: el index.html, los JS y CSS (menos el paquete del panel, App-*) y las fuentes woff2, precargados
// al instalarlo para que la app abra sin señal desde la primera visita. NUNCA guarda respuestas de /api: sin señal,
// la cola de envíos vive en IndexedDB. El registro lo hace src/conductor/pwa.ts (sin script en línea: la CSP no lo
// permite).
const pwaConductor = VitePWA({
  injectRegister: false,
  registerType: 'autoUpdate',
  filename: 'sw-conductor.js',
  manifestFilename: 'manifest-conductor.webmanifest',
  includeManifestIcons: false,
  manifest: {
    id: '/conductor/',
    name: 'Viajes Conductores',
    short_name: 'Viajes',
    description: 'Viajes, gastos y novedades de los conductores.',
    lang: 'es-CO',
    scope: '/conductor/',
    start_url: '/conductor/',
    display: 'standalone',
    orientation: 'portrait',
    background_color: '#f8fafc',
    theme_color: '#0f172a',
    icons: [
      { src: '/conductor-icono-192.png', sizes: '192x192', type: 'image/png' },
      { src: '/conductor-icono-512.png', sizes: '512x512', type: 'image/png' },
      { src: '/conductor-icono-maskable-512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
    ],
  },
  workbox: {
    globPatterns: ['index.html', 'conductor-icono-*.png', 'assets/*.{js,css,woff2}'],
    globIgnores: ['assets/App-*'],
    navigateFallback: '/index.html',
    navigateFallbackAllowlist: [/^\/conductor(\/|$)/],
    navigateFallbackDenylist: [/^\/api\//],
    cleanupOutdatedCaches: true,
    clientsClaim: true,
    skipWaiting: true,
    runtimeCaching: [
      {
        urlPattern: ({ url, sameOrigin }) => sameOrigin && url.pathname.startsWith('/assets/'),
        handler: 'CacheFirst',
        options: {
          cacheName: 'conductor-archivos',
          expiration: { maxEntries: 80, maxAgeSeconds: 60 * 60 * 24 * 60 },
          cacheableResponse: { statuses: [200] },
        },
      },
    ],
  },
})

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    pwaConductor,
  ],
  server: {
    port: 5173,
    strictPort: true,
    proxy: proxyApi(false),
  },
  preview: {
    port: 4173,
    strictPort: true,
    host: 'localhost',
    https: httpsPreview,
    proxy: proxyApi(true),
  },
  test: {
    globals: true,
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    coverage: {
      provider: 'v8',
      reporter: ['text', 'json', 'html']
    }
  }
})
