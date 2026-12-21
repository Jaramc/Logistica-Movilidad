import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { useClaveIdempotencia } from '../../api/idempotencia';
import { ArrowLeftRight, Building2, Plus, Route } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { Contador } from '../../components/ui/Contador';
import { Esqueleto, FilaEsqueleto, FilaVacia, Pastilla, type Tono } from '../../components/ui/Estados';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { Presencia } from '../../components/ui/Presencia';
import ProcesadorLiquidaciones from '../../components/ProcesadorLiquidaciones';
import { useSesion } from '../auth/sesionContext';
import { describirSaldo, formatCOP } from '../planillas/utils/money';
import { hoyLocalISO } from '../../lib/fechas';
import { listarConductores } from '../conductores/conductoresApi';
import { registrarPago } from '../conductores/conductoresApi';
import { listarVehiculos } from '../vehiculos/vehiculosApi';
import { SoportesViaje } from '../soportes/SoportesViaje';
import { AlertasViaje } from './AlertasViaje';
import { ConciliacionViaje } from './ConciliacionViaje';
import { ExpedienteViaje } from './ExpedienteViaje';
import { SemaforoViaje } from './SemaforoViaje';
import {
  abrirViaje,
  aprobarViaje,
  liquidarConSoportes,
  listarViajes,
  obtenerViaje,
  reabrirViaje,
  registrarTraslado,
  type EstadoViaje,
  type FiltrosViajes,
  type MedioTraslado,
  type ModoLiquidacion,
  type Semaforo,
  type ViajeDetalle,
} from './viajesApi';

const CLAVE = (pagina: number, filtros: FiltrosViajes) => ['viajes', pagina, filtros];
const ESTADOS: EstadoViaje[] = ['Abierto', 'EnRevision', 'Aprobado', 'Saldado'];
const TONO_ESTADO: Record<EstadoViaje, Tono> = { Abierto: 'azul', EnRevision: 'ambar', Aprobado: 'verde', Saldado: 'neutro' };
const SEMAFOROS: Semaforo[] = ['Rojo', 'Amarillo', 'Verde'];
const SELECT = 'mt-1 campo px-2 py-1 text-sm';
const MEDIOS: MedioTraslado[] = ['Transferencia', 'Efectivo', 'Giro'];

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

export function ViajesPage() {
  const avisar = useAvisar();
  const { usuario } = useSesion();
  const puedeEscribir = usuario?.roles.some((r) => r === 'Administrador' || r === 'Revisor') ?? false;
  const esAdministrador = usuario?.roles.includes('Administrador') ?? false;

  const [pagina, setPagina] = useState(1);
  const [filtros, setFiltros] = useState<FiltrosViajes>({});
  const [viajeId, setViajeId] = useState<number | null>(null);
  // borradorId: planilla que llegó de la app y se abre en el procesador para revisarla.
  const [procesandoPlanillaDe, setProcesandoPlanillaDe] = useState<{ viajeId: number; borradorId?: number } | null>(null);
  const [mostrarAbrir, setMostrarAbrir] = useState(false);

  const queryClient = useQueryClient();
  const { data, isLoading, error } = useQuery({
    queryKey: CLAVE(pagina, filtros),
    queryFn: () => listarViajes(pagina, 20, filtros),
  });
  const { data: conductores = [] } = useQuery({ queryKey: ['conductores', 'todos'], queryFn: () => listarConductores() });
  const filtrar = (cambio: Partial<FiltrosViajes>) => {
    setFiltros((f) => ({ ...f, ...cambio }));
    setPagina(1);
  };

  const refrescarLista = () => queryClient.invalidateQueries({ queryKey: ['viajes'] });

  if (procesandoPlanillaDe !== null) {
    return (
      <div className="max-w-[1600px] mx-auto px-4 sm:px-6 pt-4">
        <Button variant="outline" size="sm" onClick={() => setProcesandoPlanillaDe(null)} className="mb-2">
          ← Volver a Viajes
        </Button>
        <ProcesadorLiquidaciones
          viajeId={procesandoPlanillaDe.viajeId}
          planillaBorradorId={procesandoPlanillaDe.borradorId}
          onGuardado={() => {
            setProcesandoPlanillaDe(null);
            void refrescarLista();
          }}
        />
      </div>
    );
  }

  if (viajeId !== null) {
    return (
      <DetalleViaje
        viajeId={viajeId}
        puedeEscribir={puedeEscribir}
        esAdministrador={esAdministrador}
        onVolver={() => setViajeId(null)}
        onCargarPlanilla={(id, borradorId) => setProcesandoPlanillaDe({ viajeId: id, borradorId })}
        onCambio={refrescarLista}
      />
    );
  }

  return (
    <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 className="text-2xl font-bold text-slate-900">Viajes</h2>
          <p className="text-sm text-texto-suave">Un viaje por conductor y por vehículo mientras esté abierto o en revisión.</p>
        </div>
        {puedeEscribir && (
          <Button leftIcon={<Plus className="h-4 w-4" aria-hidden="true" />} aria-expanded={mostrarAbrir} onClick={() => setMostrarAbrir((v) => !v)}>
            Abrir viaje
          </Button>
        )}
      </div>

      <div className="flex flex-wrap items-end gap-3" role="search" aria-label="Filtros de viajes">
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Semáforo</span>
          <select aria-label="Filtrar por semáforo" value={filtros.semaforo ?? ''} onChange={(e) => filtrar({ semaforo: e.target.value as Semaforo | '' })} className={SELECT}>
            <option value="">Todos</option>
            {SEMAFOROS.map((s) => (
              <option key={s} value={s}>
                {s}
              </option>
            ))}
          </select>
        </div>
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Estado</span>
          <select aria-label="Filtrar por estado" value={filtros.estado ?? ''} onChange={(e) => filtrar({ estado: e.target.value as EstadoViaje | '' })} className={SELECT}>
            <option value="">Todos</option>
            {ESTADOS.map((e) => (
              <option key={e} value={e}>
                {e}
              </option>
            ))}
          </select>
        </div>
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Conductor</span>
          <select aria-label="Filtrar por conductor"
            value={filtros.conductorId ?? ''}
            onChange={(e) => filtrar({ conductorId: e.target.value ? Number(e.target.value) : undefined })}
            className={SELECT}
          >
            <option value="">Todos</option>
            {conductores.map((c) => (
              <option key={c.id} value={c.id}>
                {c.codigo} · {c.nombreCompleto}
              </option>
            ))}
          </select>
        </div>
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Placa</span>
          <input aria-label="Filtrar por placa"
            value={filtros.placa ?? ''}
            onChange={(e) => filtrar({ placa: e.target.value.toUpperCase() })}
            className={`${SELECT} w-24 font-mono`}
            maxLength={6}
          />
        </div>
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Desde</span>
          <input aria-label="Filtrar desde la fecha" type="date" value={filtros.desde ?? ''} onChange={(e) => filtrar({ desde: e.target.value || undefined })} className={SELECT} />
        </div>
        <div className="flex flex-col text-xs font-medium text-slate-600">
          <span aria-hidden="true">Hasta</span>
          <input aria-label="Filtrar hasta la fecha" type="date" value={filtros.hasta ?? ''} onChange={(e) => filtrar({ hasta: e.target.value || undefined })} className={SELECT} />
        </div>
      </div>

      {error && <Alert variant="error">{textoError(error)}</Alert>}

      <Presencia abierto={mostrarAbrir}>
        {mostrarAbrir && <FormularioAbrirViaje onCerrar={() => setMostrarAbrir(false)} onCreado={() => { setMostrarAbrir(false); avisar('Nuevo viaje creado'); void refrescarLista(); }} />}
      </Presencia>

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase text-texto-suave">
            <tr>
              <th className="px-4 py-2">Semáforo</th>
              <th className="px-4 py-2">Alertas abiertas</th>
              <th className="px-4 py-2">Conductor</th>
              <th className="px-4 py-2">Placa</th>
              <th className="px-4 py-2">Cliente</th>
              <th className="px-4 py-2">Fecha inicio</th>
              <th className="px-4 py-2">Estado</th>
              <th className="px-4 py-2">Saldo del viaje</th>
              <th className="px-4 py-2" />
            </tr>
          </thead>
          <tbody className="filas">
            {isLoading && <FilaEsqueleto columnas={9} />}
            {data?.items.length === 0 && (
              <FilaVacia columnas={9} icono={Route} titulo={Object.values(filtros).some(Boolean) ? 'Ningún viaje coincide con los filtros' : 'Todavía no hay viajes'}>
                {Object.values(filtros).some(Boolean) ? 'Pruebe a quitar alguno.' : 'Aparecen aquí al abrir uno o cuando un conductor lo inicia desde la app.'}
              </FilaVacia>
            )}
            {data?.items.map((v) => (
              <tr key={v.id}>
                <td className="px-4 py-2">
                  <SemaforoViaje semaforo={v.semaforo} />
                </td>
                <td className="px-4 py-2 text-center font-mono">{v.alertasAbiertas ?? 0}</td>
                <td className="px-4 py-2">
                  {v.conductorCodigo} · {v.conductorNombre}
                </td>
                <td className="px-4 py-2 font-mono">{v.placa}</td>
                <td className="px-4 py-2">{v.cliente}</td>
                <td className="px-4 py-2 whitespace-nowrap">{v.fechaInicio}</td>
                <td className="px-4 py-2">
                  <Pastilla tono={TONO_ESTADO[v.estado]}>{v.estado}</Pastilla>
                </td>
                <td className="px-4 py-2 font-mono">{v.saldoViaje !== null ? describirSaldo(v.saldoViaje) : '—'}</td>
                <td className="px-4 py-2">
                  <Button size="sm" variant="outline" onClick={() => setViajeId(v.id)}>
                    Ver
                  </Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <div className="flex items-center justify-end gap-2 text-xs text-slate-600">
        <span>
          Página {data?.page ?? pagina} de {Math.max(1, data?.totalPages ?? 1)} · {data?.totalCount ?? 0} viajes
        </span>
        <Button size="sm" variant="outline" disabled={pagina <= 1} onClick={() => setPagina((p) => p - 1)}>
          Anterior
        </Button>
        <Button size="sm" variant="outline" disabled={pagina >= (data?.totalPages ?? 1)} onClick={() => setPagina((p) => p + 1)}>
          Siguiente
        </Button>
      </div>
    </div>
  );
}

function FormularioAbrirViaje({ onCerrar, onCreado }: { onCerrar: () => void; onCreado: () => void }) {
  const { data: conductores = [] } = useQuery({ queryKey: ['conductores', 'activos'], queryFn: () => listarConductores(true) });
  const { data: vehiculos = [] } = useQuery({ queryKey: ['vehiculos', 'activos'], queryFn: () => listarVehiculos(true) });

  const [conductorId, setConductorId] = useState('');
  const [vehiculoId, setVehiculoId] = useState('');
  const [origen, setOrigen] = useState('');
  const [destino, setDestino] = useState('');
  const [cliente, setCliente] = useState('');
  const [manifiesto, setManifiesto] = useState('');
  const [flete, setFlete] = useState(0);
  const [fechaInicio, setFechaInicio] = useState(hoyLocalISO());
  const [modo, setModo] = useState<ModoLiquidacion>('Planilla');
  const [anticipo, setAnticipo] = useState(0);
  const [medioAnticipo, setMedioAnticipo] = useState<MedioTraslado>('Transferencia');
  const [error, setError] = useState<string | null>(null);

  const mutacion = useMutation({
    mutationFn: () =>
      abrirViaje({
        conductorId: Number(conductorId),
        vehiculoId: Number(vehiculoId),
        origen,
        destino,
        cliente,
        manifiesto: manifiesto.trim() || null,
        flete,
        fechaInicio,
        modoLiquidacion: modo,
        anticipo: anticipo > 0 ? anticipo : null,
        medioAnticipo: anticipo > 0 ? medioAnticipo : null,
      }),
    onSuccess: onCreado,
    onError: (e) => setError(textoError(e)),
  });

  const enviar = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    mutacion.mutate();
  };

  return (
    <form onSubmit={enviar} className="tarjeta p-5 space-y-4">
      <div className="flex items-center justify-between">
        <h3 className="font-bold text-slate-900">Abrir viaje</h3>
        <button type="button" onClick={onCerrar} className="boton-texto">
          Cerrar
        </button>
      </div>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-3">
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Conductor
          <select
            value={conductorId}
            onChange={(e) => setConductorId(e.target.value)}
            className="mt-1.5 campo px-3 py-2.5 text-sm"
            required
          >
            <option value="">Seleccione…</option>
            {conductores.map((c) => (
              <option key={c.id} value={c.id}>
                {c.codigo} · {c.nombreCompleto}
              </option>
            ))}
          </select>
        </label>
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Vehículo
          <select
            value={vehiculoId}
            onChange={(e) => setVehiculoId(e.target.value)}
            className="mt-1.5 campo px-3 py-2.5 text-sm"
            required
          >
            <option value="">Seleccione…</option>
            {vehiculos.map((v) => (
              <option key={v.id} value={v.id}>
                {v.placa}
              </option>
            ))}
          </select>
        </label>
        <Input label="Cliente" value={cliente} onChange={(e) => setCliente(e.target.value)} maxLength={150} required />
        <Input label="Origen" value={origen} onChange={(e) => setOrigen(e.target.value)} maxLength={100} required />
        <Input label="Destino" value={destino} onChange={(e) => setDestino(e.target.value)} maxLength={100} required />
        <Input label="Manifiesto" value={manifiesto} onChange={(e) => setManifiesto(e.target.value)} maxLength={50} />
        <MoneyInput label="Flete" value={flete} onChange={setFlete} />
        <Input label="Fecha de inicio" type="date" value={fechaInicio} onChange={(e) => setFechaInicio(e.target.value)} required />
        <MoneyInput label="Anticipo inicial (opcional)" value={anticipo} onChange={setAnticipo} helperText="Lo que se le giró al salir. Queda como traslado." />
        {anticipo > 0 && (
          <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
            Medio del anticipo
            <select value={medioAnticipo} onChange={(e) => setMedioAnticipo(e.target.value as MedioTraslado)} className="mt-1.5 campo px-3 py-2.5 text-sm">
              {MEDIOS.map((m) => (
                <option key={m} value={m}>
                  {m}
                </option>
              ))}
            </select>
          </label>
        )}
      </div>
      <fieldset className="space-y-2">
        <legend className="text-xs font-bold text-slate-600 uppercase tracking-wider">¿Cómo se liquida este viaje?</legend>
        <label className="flex items-start gap-2 text-sm">
          <input type="radio" name="modo" value="Planilla" checked={modo === 'Planilla'} onChange={() => setModo('Planilla')} className="mt-1" />
          <span>
            <strong>Con la planilla</strong>
            <span className="block text-xs text-texto-suave">Como hasta ahora: la oficina digita la planilla del conductor.</span>
          </span>
        </label>
        <label className="flex items-start gap-2 text-sm">
          <input type="radio" name="modo" value="Soportes" checked={modo === 'Soportes'} onChange={() => setModo('Soportes')} className="mt-1" />
          <span>
            <strong>Con los soportes</strong>
            <span className="block text-xs text-texto-suave">
              La oficina carga las fotos o los PDF que mandó el conductor (WhatsApp, correo o papel) y pasan por la lectura y las alertas.
            </span>
          </span>
        </label>
      </fieldset>
      <div className="flex justify-end gap-2">
        <Button type="submit" isLoading={mutacion.isPending}>
          Abrir viaje
        </Button>
      </div>
    </form>
  );
}

interface DetalleViajeProps {
  viajeId: number;
  puedeEscribir: boolean;
  esAdministrador: boolean;
  onVolver: () => void;
  onCargarPlanilla: (viajeId: number, borradorId?: number) => void;
  onCambio: () => void;
}

function DetalleViaje({ viajeId, puedeEscribir, esAdministrador, onVolver, onCargarPlanilla, onCambio }: DetalleViajeProps) {
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const clave = ['viajes', 'detalle', viajeId];
  const { data: viaje, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => obtenerViaje(viajeId) });
  const [mostrarTraslado, setMostrarTraslado] = useState(false);
  const [mostrarPago, setMostrarPago] = useState(false);
  const [errorAccion, setErrorAccion] = useState<string | null>(null);
  const [advertenciasAprobar, setAdvertenciasAprobar] = useState<string[] | null>(null);
  const [pestana, setPestana] = useState<Pestana>('resumen');
  const [justificacionRojo, setJustificacionRojo] = useState<string | null>(null);

  const refrescar = () => {
    void queryClient.invalidateQueries({ queryKey: clave });
    onCambio();
  };

  const aprobar = useMutation({
    mutationFn: (justificacion?: string) => aprobarViaje(viajeId, justificacion),
    onSuccess: (r) => {
      setAdvertenciasAprobar(r.advertencias?.length ? r.advertencias : null);
      setJustificacionRojo(null);
      avisar('Viaje aprobado');
      refrescar();
    },
    onError: (e) => setErrorAccion(textoError(e)),
  });

  const reabrir = useMutation({
    mutationFn: (motivo: string) => reabrirViaje(viajeId, motivo),
    onSuccess: refrescar,
    onError: (e) => setErrorAccion(textoError(e)),
  });

  const pasarASoportes = useMutation({
    mutationFn: () => liquidarConSoportes(viajeId),
    onSuccess: () => {
      avisar('El viaje ahora se liquida con soportes');
      setPestana('soportes');
      refrescar();
    },
    onError: (e) => setErrorAccion(textoError(e)),
  });

  if (isLoading) return <Esqueleto className="mx-auto mt-8 max-w-5xl" lineas={8} />;
  if (error || !viaje) return <Alert variant="error">{textoError(error)}</Alert>;

  const enSoportes = viaje.modoLiquidacion === 'Soportes';
  const sinAprobar = viaje.estado === 'Abierto' || viaje.estado === 'EnRevision';
  const pestanas: Pestana[] = enSoportes ? ['resumen', 'soportes', 'conciliacion', 'alertas'] : ['resumen', 'soportes', 'conciliacion'];

  return (
    <div className="max-w-5xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-6">
      <div className="flex items-center justify-between">
        <Button variant="outline" size="sm" onClick={onVolver}>
          ← Volver
        </Button>
        <div className="flex items-center gap-2">
          {viaje.canalCreacion === 'Panel' && (
            <span className="inline-flex items-center gap-1 rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-700">
              <Building2 className="h-3 w-3" aria-hidden="true" />
              Creado por la oficina
            </span>
          )}
          {enSoportes && <SemaforoViaje semaforo={viaje.semaforo} abiertas={viaje.alertasAbiertas} />}
          <Pastilla tono={TONO_ESTADO[viaje.estado]}>{viaje.estado}</Pastilla>
        </div>
      </div>

      {errorAccion && (
        <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
          {errorAccion}
        </Alert>
      )}
      {advertenciasAprobar && (
        <Alert variant="warning" title="Revisa estas diferencias" onDismiss={() => setAdvertenciasAprobar(null)}>
          <ul className="list-disc pl-4 space-y-1">
            {advertenciasAprobar.map((a) => (
              <li key={a}>{a}</li>
            ))}
          </ul>
        </Alert>
      )}

      <div className="flex gap-1 border-b border-slate-200" role="tablist" aria-label="Secciones del viaje">
        {pestanas.map((p) => (
          <button
            key={p}
            type="button"
            role="tab"
            aria-selected={pestana === p}
            onClick={() => setPestana(p)}
            className={`rounded-t-control px-4 py-2 text-sm font-medium border-b-2 -mb-px transition-colors ${pestana === p ? 'border-marca text-marca-fuerte' : 'border-transparent text-texto-suave hover:border-slate-300 hover:bg-slate-100 hover:text-slate-900'}`}
          >
            {NOMBRE_PESTANA[p]}
            {p === 'alertas' && (viaje.alertasAbiertas ?? 0) > 0 && (
              <span className="ml-1 rounded-full bg-rose-100 px-1.5 text-[11px] text-rose-800">{viaje.alertasAbiertas}</span>
            )}
          </button>
        ))}
      </div>

      <div key={pestana} className="animate-aparecer space-y-6">
      {pestana === 'conciliacion' && (
        <ConciliacionViaje viajeId={viajeId} puedeJustificar={puedeEscribir && sinAprobar} onCambio={refrescar} />
      )}

      {pestana === 'alertas' && (
        <AlertasViaje viajeId={viajeId} puedeDecidir={puedeEscribir} esAdministrador={esAdministrador} onCambio={refrescar} />
      )}

      {pestana === 'soportes' && (
        <>
          {puedeEscribir && viaje.puedeLiquidarConSoportes && (
            <div className="tarjeta flex flex-wrap items-center justify-between gap-3 p-4">
              <p className="text-sm text-slate-700">
                Este viaje se liquida con la planilla. Si el conductor mandó sus soportes por WhatsApp, correo o en papel, páselo a
                liquidación con soportes para cargarlos. El cambio queda en la auditoría.
              </p>
              <Button size="sm" variant="outline" onClick={() => pasarASoportes.mutate()} isLoading={pasarASoportes.isPending}>
                Liquidar con soportes
              </Button>
            </div>
          )}
          <SoportesViaje
            viajeId={viajeId}
            puedeRevisar={puedeEscribir}
            bloqueado={viaje.estado === 'Aprobado' || viaje.estado === 'Saldado'}
            aceptaCarga={enSoportes}
          />
        </>
      )}

      {pestana === 'resumen' && (
      <>
      <div className="tarjeta p-5 grid gap-3 sm:grid-cols-2">
        <div>
          <p className="text-xs uppercase text-texto-suave">Conductor</p>
          <p className="font-semibold">{viaje.conductorCodigo} · {viaje.conductorNombre}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Placa</p>
          <p className="font-semibold font-mono">{viaje.placa}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Ruta</p>
          <p className="font-semibold">{viaje.origen} → {viaje.destino}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Cliente</p>
          <p className="font-semibold">{viaje.cliente}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Flete</p>
          <p className="font-semibold font-mono">{formatCOP(viaje.flete)}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Anticipo (traslados)</p>
          <p className="font-semibold font-mono"><Contador valor={viaje.anticipoTraslados} /></p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Saldo del viaje</p>
          <p className="font-semibold font-mono">{viaje.saldoViaje !== null ? describirSaldo(viaje.saldoViaje) : 'Sin aprobar'}</p>
        </div>
        <div>
          <p className="text-xs uppercase text-texto-suave">Pendiente</p>
          <p className="font-semibold font-mono">{viaje.pendiente !== null ? <Contador valor={viaje.pendiente} formato={describirSaldo} /> : '—'}</p>
        </div>
      </div>

      <div className="tarjeta p-5 space-y-3">
        <div className="flex items-center justify-between">
          <h3 className="font-bold text-slate-900">Traslados</h3>
          {puedeEscribir && (viaje.estado === 'Abierto' || viaje.estado === 'EnRevision') && (
            <Button size="sm" onClick={() => setMostrarTraslado((v) => !v)}>
              Registrar traslado
            </Button>
          )}
        </div>
        <Presencia abierto={mostrarTraslado}>
          {mostrarTraslado && <FormularioTraslado
            viajeId={viajeId}
            onCreado={() => {
              setMostrarTraslado(false);
              avisar('Traslado guardado');
              refrescar();
            }}
          />}
        </Presencia>
        <table className="min-w-full text-xs">
          <thead className="bg-slate-50 text-left uppercase text-texto-suave">
            <tr>
              <th className="px-3 py-2">Fecha</th>
              <th className="px-3 py-2">Valor</th>
              <th className="px-3 py-2">Medio</th>
              <th className="px-3 py-2">Nota</th>
            </tr>
          </thead>
          <tbody className="filas">
            {viaje.traslados.length === 0 && (
              <FilaVacia columnas={4} icono={ArrowLeftRight} titulo="Sin traslados registrados." />
            )}
            {viaje.traslados.map((t) => (
              <tr key={t.id}>
                <td className="px-3 py-2 whitespace-nowrap">{t.fecha}</td>
                <td className="px-3 py-2 font-mono">{formatCOP(t.valor)}</td>
                <td className="px-3 py-2">{t.medio}</td>
                <td className="px-3 py-2">{t.nota ?? '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <div className="tarjeta p-5 space-y-3">
        <div className="flex items-center justify-between">
          <h3 className="font-bold text-slate-900">Planilla</h3>
          {puedeEscribir && (viaje.estado === 'Abierto' || viaje.estado === 'EnRevision') && viaje.planillaId === null && (
            <Button size="sm" onClick={() => onCargarPlanilla(viajeId)}>
              Cargar planilla
            </Button>
          )}
        </div>
        {viaje.planillaPendiente && viaje.planillaId !== null ? (
          <div className="flex flex-wrap items-center justify-between gap-2">
            <p className="text-sm text-amber-800">
              La planilla llegó de la app y nadie la ha revisado. Ábrela, corrige lo que haga falta y guárdala antes de aprobar.
            </p>
            {puedeEscribir && (viaje.estado === 'Abierto' || viaje.estado === 'EnRevision') && (
              <Button size="sm" onClick={() => onCargarPlanilla(viajeId, viaje.planillaId!)}>
                Revisar planilla
              </Button>
            )}
          </div>
        ) : (
          <p className="text-sm text-slate-600">
            {viaje.planillaId !== null ? `Planilla #${viaje.planillaId} guardada.` : 'Este viaje todavía no tiene una planilla guardada.'}
          </p>
        )}
        {viaje.avisosPlanilla && viaje.avisosPlanilla.length > 0 && (
          <Alert variant="warning" title="Revisa las fechas de la planilla">
            <ul className="list-disc pl-5 space-y-1">
              {viaje.avisosPlanilla.map((aviso) => (
                <li key={aviso}>{aviso}</li>
              ))}
            </ul>
          </Alert>
        )}
      </div>

      {(viaje.estado === 'Aprobado' || viaje.estado === 'Saldado') && enSoportes && (
        <ExpedienteViaje viajeId={viajeId} expedientes={viaje.expedientes ?? 0} pendiente={viaje.expedientePendiente ?? false} />
      )}
      {viaje.justificacionAprobacion && (
        <Alert variant="warning" title="Aprobado en rojo">
          {viaje.justificacionAprobacion}
        </Alert>
      )}

      {puedeEscribir && sinAprobar && justificacionRojo !== null && (
        <div className="animate-aparecer bg-rose-50 border border-rose-200 rounded-tarjeta p-4 space-y-2" role="region" aria-label="Aprobar en rojo">
          <p className="text-sm text-rose-900">El viaje está en rojo. Para aprobarlo, deja la justificación (queda en el viaje y en la auditoría).</p>
          <Input label="Justificación" value={justificacionRojo} onChange={(e) => setJustificacionRojo(e.target.value)} maxLength={500} />
          <div className="flex justify-end gap-2">
            <Button size="sm" variant="ghost" onClick={() => setJustificacionRojo(null)}>
              Cancelar
            </Button>
            <Button
              size="sm"
              variant="danger"
              isLoading={aprobar.isPending}
              disabled={!justificacionRojo.trim()}
              onClick={() => aprobar.mutate(justificacionRojo.trim())}
            >
              Aprobar en rojo
            </Button>
          </div>
        </div>
      )}

      <div className="flex flex-wrap gap-2 items-center">
        {puedeEscribir && sinAprobar && (
          <BotonAprobar
            viaje={viaje}
            esAdministrador={esAdministrador}
            cargando={aprobar.isPending}
            onAprobar={() => aprobar.mutate(undefined)}
            onPedirJustificacion={() => setJustificacionRojo('')}
          />
        )}
        {puedeEscribir && (viaje.estado === 'Aprobado' || viaje.estado === 'Saldado') && (
          <Button variant="secondary" onClick={() => setMostrarPago((v) => !v)}>
            Registrar pago o descuento
          </Button>
        )}
        {esAdministrador && (viaje.estado === 'Aprobado' || viaje.estado === 'Saldado') && (
          <Button
            variant="outline"
            isLoading={reabrir.isPending}
            onClick={() => {
              const motivo = window.prompt('Motivo de la reapertura:');
              if (!motivo || !motivo.trim()) return;
              if (motivo.trim().length > 200) {
                window.alert('El motivo no puede exceder 200 caracteres.');
                return;
              }
              reabrir.mutate(motivo.trim());
            }}
          >
            Reabrir viaje
          </Button>
        )}
      </div>

      <Presencia abierto={mostrarPago}>
        {mostrarPago && <FormularioPago
          conductorId={viaje.conductorId}
          viajeId={viajeId}
          onCreado={() => {
            setMostrarPago(false);
            avisar('Movimiento registrado');
            refrescar();
          }}
        />}
      </Presencia>
      </>
      )}
      </div>
    </div>
  );
}

type Pestana = 'resumen' | 'soportes' | 'conciliacion' | 'alertas';
const NOMBRE_PESTANA: Record<Pestana, string> = { resumen: 'Resumen', soportes: 'Soportes', conciliacion: 'Conciliación', alertas: 'Alertas' };

/**
 * Aprobar (fase 3): en modo Soportes, con alertas abiertas el botón explica cuántas faltan; en rojo,
 * solo un Administrador, que debe dejar la justificación. En modo Planilla, como siempre.
 */
function BotonAprobar({
  viaje,
  esAdministrador,
  cargando,
  onAprobar,
  onPedirJustificacion,
}: {
  viaje: ViajeDetalle;
  esAdministrador: boolean;
  cargando: boolean;
  onAprobar: () => void;
  onPedirJustificacion: () => void;
}) {
  if (viaje.modoLiquidacion === 'Soportes') {
    const abiertas = viaje.alertasAbiertas ?? 0;
    if (abiertas > 0) {
      return (
        <div className="flex items-center gap-2">
          <Button variant="success" disabled>
            Aprobar viaje
          </Button>
          <span className="text-sm text-amber-800">
            {abiertas === 1 ? 'Falta 1 alerta por decidir' : `Faltan ${abiertas} alertas por decidir`} antes de aprobar.
          </span>
        </div>
      );
    }
    if (viaje.semaforo === 'Rojo') {
      return esAdministrador ? (
        <Button variant="danger" onClick={onPedirJustificacion}>
          Aprobar en rojo…
        </Button>
      ) : (
        <div className="flex items-center gap-2">
          <Button variant="success" disabled>
            Aprobar viaje
          </Button>
          <span className="text-sm text-rose-800">El viaje está en rojo: solo un Administrador puede aprobarlo.</span>
        </div>
      );
    }
  }
  return (
    <Button variant="success" isLoading={cargando} onClick={onAprobar}>
      Aprobar viaje
    </Button>
  );
}

function FormularioTraslado({ viajeId, onCreado }: { viajeId: number; onCreado: () => void }) {
  const [fecha, setFecha] = useState(hoyLocalISO());
  const [valor, setValor] = useState(0);
  const [medio, setMedio] = useState<MedioTraslado>('Transferencia');
  const [nota, setNota] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [clave, renovarClave] = useClaveIdempotencia();

  const mutacion = useMutation({
    mutationFn: () => registrarTraslado(viajeId, { fecha, valor, medio, nota: nota.trim() || null }, clave),
    onSuccess: () => {
      renovarClave();
      onCreado();
    },
    onError: (e) => setError(textoError(e)),
  });

  return (
    <div className="bg-slate-50 border border-slate-200 rounded-xl p-4 space-y-3">
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-4">
        <Input label="Fecha" type="date" value={fecha} onChange={(e) => setFecha(e.target.value)} />
        <MoneyInput label="Valor" value={valor} onChange={setValor} />
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Medio
          <select value={medio} onChange={(e) => setMedio(e.target.value as MedioTraslado)} className="mt-1.5 campo px-3 py-2.5 text-sm">
            {MEDIOS.map((m) => (
              <option key={m} value={m}>
                {m}
              </option>
            ))}
          </select>
        </label>
        <Input label="Nota" value={nota} onChange={(e) => setNota(e.target.value)} maxLength={200} />
      </div>
      <div className="flex justify-end">
        <Button size="sm" isLoading={mutacion.isPending} disabled={valor <= 0} onClick={() => mutacion.mutate()}>
          Guardar traslado
        </Button>
      </div>
    </div>
  );
}

function FormularioPago({ conductorId, viajeId, onCreado }: { conductorId: number; viajeId: number; onCreado: () => void }) {
  const [tipo, setTipo] = useState<'PagoEmpresa' | 'DescuentoNomina'>('PagoEmpresa');
  const [valor, setValor] = useState(0);
  const [fecha, setFecha] = useState(hoyLocalISO());
  const [error, setError] = useState<string | null>(null);

  const [clave, renovarClave] = useClaveIdempotencia();

  const mutacion = useMutation({
    mutationFn: () => registrarPago(conductorId, { viajeId, tipo, valor, fecha }, clave),
    onSuccess: () => {
      renovarClave();
      onCreado();
    },
    onError: (e) => setError(textoError(e)),
  });

  return (
    <div className="bg-slate-50 border border-slate-200 rounded-xl p-4 space-y-3">
      <h4 className="font-semibold text-slate-800 text-sm">Registrar pago o descuento</h4>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-3">
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Tipo
          <select value={tipo} onChange={(e) => setTipo(e.target.value as typeof tipo)} className="mt-1.5 campo px-3 py-2.5 text-sm">
            <option value="PagoEmpresa">La empresa le paga</option>
            <option value="DescuentoNomina">Se le descuenta de nómina</option>
          </select>
        </label>
        <MoneyInput label="Valor" value={valor} onChange={setValor} />
        <Input label="Fecha" type="date" value={fecha} onChange={(e) => setFecha(e.target.value)} />
      </div>
      <div className="flex justify-end">
        <Button size="sm" isLoading={mutacion.isPending} disabled={valor <= 0} onClick={() => mutacion.mutate()}>
          Guardar
        </Button>
      </div>
    </div>
  );
}
