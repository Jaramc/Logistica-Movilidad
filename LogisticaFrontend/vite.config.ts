/// <reference types="vitest/config" />
import { readFileSync } from 'node:fs'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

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

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss()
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
