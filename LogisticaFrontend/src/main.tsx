import { StrictMode, Suspense, lazy } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import { esRutaDelConductor, prepararAppConductor } from './conductor/pwa'

// Dos aplicaciones en el mismo sitio, cada una en su propio paquete (carga diferida): el celular del conductor
// no descarga el código del panel, ni el panel el de la app del conductor.
const delConductor = esRutaDelConductor(window.location.pathname)
const App = delConductor ? lazy(() => import('./conductor/AppConductor')) : lazy(() => import('./App.tsx'))
if (delConductor) prepararAppConductor()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Suspense fallback={null}>
      <App />
    </Suspense>
  </StrictMode>,
)
