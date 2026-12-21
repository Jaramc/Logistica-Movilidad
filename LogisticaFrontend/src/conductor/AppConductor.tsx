import { useCallback, useEffect, useState } from 'react';
import { QueryCache, QueryClient, QueryClientProvider, useQuery, useQueryClient } from '@tanstack/react-query';
import { Home, MessageSquareWarning, Route, User } from 'lucide-react';
import { ApiError } from '../api/types';
import { conductorApi, type SesionConductor } from './api/conductorApi';
import { alPerderSesion, codigoDe, mensajeDeError } from './api/clienteConductor';
import { vaciarCola } from './cola/colaSinSenal';
import { useCola } from './cola/useCola';
import { Aviso, BotonGrande, Cargando } from './componentes/comunes';
import { Pendientes } from './componentes/Pendientes';
import { AutorizacionDatos, CambiarClave, Ingresar } from './pantallas/Acceso';
import { AgregarGasto, ReportarNovedad } from './pantallas/Envios';
import { Perfil } from './pantallas/Perfil';
import { AbrirViaje, DetalleViaje, Inicio, MisViajes, NoEncontrado } from './pantallas/Viajes';
import { navegar, useRuta, type Ruta } from './ruta';

function crearCliente(alPendienteConsentimiento: () => void) {
  return new QueryClient({
    queryCache: new QueryCache({
      onError: (error) => {
        if (codigoDe(error) === 'consentimiento_pendiente') alPendienteConsentimiento();
      },
    }),
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        refetchOnWindowFocus: true,
        retry: (fallos, error) => !(error instanceof ApiError && error.status >= 400 && error.status < 500) && fallos < 2,
      },
    },
  });
}

const PESTANAS: { ruta: Ruta; texto: string; icono: typeof Home }[] = [
  { ruta: { nombre: 'inicio' }, texto: 'Inicio', icono: Home },
  { ruta: { nombre: 'viajes' }, texto: 'Mis viajes', icono: Route },
  { ruta: { nombre: 'novedad' }, texto: 'Novedad', icono: MessageSquareWarning },
  { ruta: { nombre: 'perfil' }, texto: 'Perfil', icono: User },
];

function pestanaDe(ruta: Ruta): Ruta['nombre'] {
  if (ruta.nombre === 'viaje' || ruta.nombre === 'gasto') return 'viajes';
  if (ruta.nombre === 'abrir-viaje') return 'inicio';
  return ruta.nombre;
}

function Aplicacion({ sesion, onSalir }: { sesion: SesionConductor; onSalir: () => void }) {
  const { ruta, visita } = useRuta();
  const cliente = useQueryClient();
  const alEnviar = useCallback(() => void cliente.invalidateQueries({ queryKey: ['conductor'] }), [cliente]);
  const { pendientes, enviando, reintentar } = useCola(alEnviar);

  const salir = async (borrarPendientes: boolean) => {
    try {
      await conductorApi.salir();
    } catch {
      // Sin señal o la sesión ya había vencido: igual se sale en este celular.
    }
    if (borrarPendientes) await vaciarCola();
    cliente.removeQueries({ predicate: (q) => q.queryKey[0] === 'conductor' && q.queryKey[1] !== 'sesion' });
    onSalir();
  };

  const activa = pestanaDe(ruta);
  return (
    <div className="min-h-dvh bg-fondo">
      <header className="sticky top-0 z-10 bg-barra px-4 py-3 text-white">
        <p className="mx-auto max-w-xl text-lg font-bold">Viajes Conductores</p>
      </header>
      <Pendientes pendientes={pendientes} enviando={enviando} onReintentar={() => void reintentar()} />
      <main>
        {ruta.nombre === 'inicio' && <Inicio />}
        {ruta.nombre === 'viajes' && <MisViajes />}
        {ruta.nombre === 'viaje' && <DetalleViaje key={ruta.id} id={ruta.id} />}
        {ruta.nombre === 'abrir-viaje' && <AbrirViaje />}
        {ruta.nombre === 'gasto' && <AgregarGasto key={visita} viajeId={ruta.viajeId} />}
        {ruta.nombre === 'novedad' && <ReportarNovedad key={visita} viajeId={ruta.viajeId} />}
        {ruta.nombre === 'perfil' && <Perfil sesion={sesion} pendientes={pendientes} onSalir={salir} />}
        {ruta.nombre === 'no-encontrado' && <NoEncontrado />}
      </main>
      <nav aria-label="Menú" className="fixed inset-x-0 bottom-0 z-10 border-t border-slate-200 bg-white pb-[env(safe-area-inset-bottom)]">
        <ul className="mx-auto grid max-w-xl grid-cols-4">
          {PESTANAS.map(({ ruta: destino, texto, icono: Icono }) => (
            <li key={texto}>
              <button
                type="button"
                onClick={() => navegar(destino)}
                aria-current={activa === destino.nombre ? 'page' : undefined}
                className={`flex min-h-16 w-full flex-col items-center justify-center gap-0.5 text-sm font-bold ${activa === destino.nombre ? 'text-marca' : 'text-slate-600'}`}
              >
                <Icono className="h-6 w-6" aria-hidden="true" />
                {texto}
              </button>
            </li>
          ))}
        </ul>
      </nav>
    </div>
  );
}

const CLAVE_SESION = ['conductor', 'sesion'] as const;

/** La sesión del conductor. null = no ha ingresado (o la sesión venció). */
async function leerSesion(): Promise<SesionConductor | null> {
  try {
    return await conductorApi.sesion();
  } catch (error) {
    if (error instanceof ApiError && (error.status === 401 || error.status === 403)) return null;
    throw error;
  }
}

function Puerta() {
  const cliente = useQueryClient();
  const sesion = useQuery({ queryKey: CLAVE_SESION, queryFn: leerSesion, staleTime: Infinity, retry: 1 });
  const [cedula, setCedula] = useState<string | null>(null);
  const fijar = useCallback((s: SesionConductor | null) => cliente.setQueryData(CLAVE_SESION, s), [cliente]);

  useEffect(() => alPerderSesion(() => {
    cliente.removeQueries({ predicate: (q) => q.queryKey[0] === 'conductor' && q.queryKey[1] !== 'sesion' });
    fijar(null);
  }), [cliente, fijar]);

  // Si la API dice que falta la autorización de datos (por ejemplo, cambió la versión), se vuelve a pedir.
  useEffect(() => {
    const alPendiente = () => {
      const actual = cliente.getQueryData<SesionConductor | null>(CLAVE_SESION);
      if (actual) fijar({ ...actual, requiereConsentimiento: true });
    };
    window.addEventListener('conductor:consentimiento', alPendiente);
    return () => window.removeEventListener('conductor:consentimiento', alPendiente);
  }, [cliente, fijar]);

  if (sesion.isPending) return <Cargando />;
  if (sesion.isError) {
    return (
      <main className="mx-auto max-w-md space-y-4 px-5 py-10">
        <Aviso tipo="error">{mensajeDeError(sesion.error, 'No pudimos abrir la app.')}</Aviso>
        <BotonGrande onClick={() => void sesion.refetch()}>Intentar de nuevo</BotonGrande>
      </main>
    );
  }
  const actual = sesion.data;
  if (!actual) {
    return (
      <Ingresar
        onIngreso={(s, c) => {
          setCedula(c);
          fijar(s);
        }}
      />
    );
  }
  if (actual.requiereCambioClave) {
    return <CambiarClave sesion={actual} cedula={cedula} pedirActual={false} onListo={fijar} />;
  }
  if (actual.requiereConsentimiento) {
    return <AutorizacionDatos onAceptada={() => fijar({ ...actual, requiereConsentimiento: false })} />;
  }
  return <Aplicacion sesion={actual} onSalir={() => fijar(null)} />;
}

export default function AppConductor() {
  const [cliente] = useState(() => crearCliente(() => window.dispatchEvent(new Event('conductor:consentimiento'))));
  return (
    <QueryClientProvider client={cliente}>
      <Puerta />
    </QueryClientProvider>
  );
}
