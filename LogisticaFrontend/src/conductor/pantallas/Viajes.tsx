import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ChevronRight, FileDown, MessageSquareWarning, Plus, Route, Truck } from 'lucide-react';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { ApiError } from '../../api/types';
import { conductorApi, type ViajeResumen } from '../api/conductorApi';
import { mensajeDeError } from '../api/clienteConductor';
import { Aviso, BotonGrande, Cargando, EstadoDeSoporte, EstadoDeViaje, Pantalla, Tarjeta } from '../componentes/comunes';
import { descargar, enPesos, fechaCorta } from '../componentes/formato';
import { useEnLinea } from '../componentes/useEnLinea';
import { navegar } from '../ruta';
import { claves } from '../api/clavesConsulta';

function FilaViaje({ viaje }: { viaje: ViajeResumen }) {
  return (
    <button
      type="button"
      onClick={() => navegar({ nombre: 'viaje', id: viaje.id })}
      className="flex w-full items-center gap-3 rounded-2xl border border-slate-200 bg-white p-4 text-left shadow-xs active:bg-slate-50"
    >
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-center gap-2">
          <span className="font-mono text-lg font-bold text-slate-900">{viaje.placa}</span>
          <EstadoDeViaje estado={viaje.estado} />
        </div>
        <p className="mt-1 truncate text-base text-slate-800">{viaje.origen} → {viaje.destino}</p>
        <p className="text-sm text-slate-600">
          {fechaCorta(viaje.fechaInicio)} · {viaje.soportes} {viaje.soportes === 1 ? 'gasto' : 'gastos'} · {enPesos(viaje.totalDeclarado)}
        </p>
      </div>
      <ChevronRight className="h-6 w-6 shrink-0 text-slate-400" aria-hidden="true" />
    </button>
  );
}

export function Inicio() {
  const perfil = useQuery({ queryKey: claves.perfil, queryFn: conductorApi.perfil });
  const viajes = useQuery({ queryKey: claves.viajes, queryFn: () => conductorApi.viajes(1) });
  const enLinea = useEnLinea();
  const abierto = viajes.data?.items.find((v) => v.estado === 'Abierto');

  return (
    <Pantalla titulo={perfil.data ? `Hola, ${perfil.data.nombre.split(' ')[0]}` : 'Inicio'}>
      <div className="space-y-4">
        {viajes.isPending && <Cargando />}
        {viajes.isError && <Aviso tipo="error">{mensajeDeError(viajes.error, 'No pudimos cargar tus viajes.')}</Aviso>}
        {viajes.isSuccess && abierto && (
          <Tarjeta className="border-2 border-marca">
            <p className="text-sm font-bold uppercase tracking-wider text-marca">Viaje abierto</p>
            <p className="mt-1 font-mono text-3xl font-extrabold text-slate-900">{abierto.placa}</p>
            <p className="mt-1 text-xl font-semibold text-slate-800">{abierto.origen} → {abierto.destino}</p>
            <p className="text-base text-slate-600">
              Desde el {fechaCorta(abierto.fechaInicio)} · {abierto.soportes} {abierto.soportes === 1 ? 'gasto' : 'gastos'}
            </p>
            <div className="mt-4 space-y-3">
              <BotonGrande icono={<Plus className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'gasto', viajeId: abierto.id })}>
                Agregar gasto
              </BotonGrande>
              <BotonGrande variante="secundario" onClick={() => navegar({ nombre: 'viaje', id: abierto.id })}>Ver el viaje</BotonGrande>
            </div>
          </Tarjeta>
        )}
        {viajes.isSuccess && !abierto && (
          <Tarjeta>
            <p className="text-lg font-semibold text-slate-900">No tienes un viaje abierto.</p>
            {!enLinea && <p className="mt-1 text-base text-slate-700">Para abrir un viaje necesitas señal.</p>}
            <div className="mt-4">
              <BotonGrande icono={<Truck className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'abrir-viaje' })}>
                Abrir viaje
              </BotonGrande>
            </div>
          </Tarjeta>
        )}
        {perfil.data && (
          <Tarjeta>
            <p className="text-sm font-bold uppercase tracking-wider text-slate-600">Tu saldo</p>
            <p className="mt-1 text-2xl font-extrabold text-slate-900">{perfil.data.saldoTexto}</p>
          </Tarjeta>
        )}
        <div className="grid grid-cols-2 gap-3">
          <BotonGrande variante="secundario" icono={<Route className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'viajes' })}>
            Mis viajes
          </BotonGrande>
          <BotonGrande variante="secundario" icono={<MessageSquareWarning className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'novedad' })}>
            Novedad
          </BotonGrande>
        </div>
      </div>
    </Pantalla>
  );
}

export function MisViajes() {
  const [pagina, setPagina] = useState(1);
  const viajes = useQuery({ queryKey: [...claves.viajes, pagina], queryFn: () => conductorApi.viajes(pagina) });
  return (
    <Pantalla titulo="Mis viajes" volverA={{ nombre: 'inicio' }}>
      {viajes.isPending && <Cargando />}
      {viajes.isError && <Aviso tipo="error">{mensajeDeError(viajes.error, 'No pudimos cargar tus viajes.')}</Aviso>}
      {viajes.isSuccess && viajes.data.items.length === 0 && <p className="text-lg text-slate-700">Todavía no tienes viajes.</p>}
      <div className="space-y-3">
        {viajes.data?.items.map((v) => <FilaViaje key={v.id} viaje={v} />)}
      </div>
      {viajes.data && viajes.data.totalPages > 1 && (
        <div className="mt-4 grid grid-cols-2 gap-3">
          <BotonGrande variante="secundario" disabled={pagina <= 1} onClick={() => setPagina((p) => p - 1)}>Anteriores</BotonGrande>
          <BotonGrande variante="secundario" disabled={pagina >= viajes.data.totalPages} onClick={() => setPagina((p) => p + 1)}>Siguientes</BotonGrande>
        </div>
      )}
    </Pantalla>
  );
}

export function NoEncontrado() {
  return (
    <Pantalla titulo="No encontrado">
      <p className="text-lg text-slate-700">No encontramos lo que buscas. Puede que no exista o que no sea tuyo.</p>
      <div className="mt-6"><BotonGrande onClick={() => navegar({ nombre: 'inicio' })}>Ir al inicio</BotonGrande></div>
    </Pantalla>
  );
}

export function DetalleViaje({ id }: { id: number }) {
  const cliente = useQueryClient();
  const viaje = useQuery({ queryKey: claves.viaje(id), queryFn: () => conductorApi.viaje(id), retry: (n, e) => !(e instanceof ApiError && e.status === 404) && n < 2 });
  const [confirmarCierre, setConfirmarCierre] = useState(false);
  const [aviso, setAviso] = useState<{ tipo: 'error' | 'exito'; texto: string } | null>(null);
  const cerrar = useMutation({
    mutationFn: () => conductorApi.cerrarViaje(id),
    onSuccess: (detalle) => {
      cliente.setQueryData(claves.viaje(id), detalle);
      void cliente.invalidateQueries({ queryKey: claves.viajes });
      setConfirmarCierre(false);
      setAviso({ tipo: 'exito', texto: 'Listo. La oficina ya puede revisar tu viaje.' });
    },
    onError: (err) => setAviso({ tipo: 'error', texto: mensajeDeError(err) }),
  });
  const [descargando, setDescargando] = useState(false);
  const bajarPdf = async () => {
    setDescargando(true);
    try {
      descargar(await conductorApi.liquidacion(id), `liquidacion-viaje-${id}.pdf`);
    } catch (err) {
      setAviso({ tipo: 'error', texto: mensajeDeError(err, 'No pudimos descargar la liquidación.') });
    } finally {
      setDescargando(false);
    }
  };

  if (viaje.isError && viaje.error instanceof ApiError && viaje.error.status === 404) return <NoEncontrado />;
  const v = viaje.data;
  return (
    <Pantalla titulo={v ? `Viaje ${v.placa}` : 'Viaje'} volverA={{ nombre: 'viajes' }}>
      {viaje.isPending && <Cargando />}
      {viaje.isError && <Aviso tipo="error">{mensajeDeError(viaje.error, 'No pudimos cargar el viaje.')}</Aviso>}
      {v && (
        <div className="space-y-4">
          <Tarjeta>
            <div className="flex items-center justify-between gap-2">
              <span className="text-xl font-bold text-slate-900">{v.origen} → {v.destino}</span>
              <EstadoDeViaje estado={v.estado} />
            </div>
            <dl className="mt-3 grid grid-cols-2 gap-x-3 gap-y-1 text-base">
              <dt className="text-slate-600">Cliente</dt><dd className="font-medium text-slate-900">{v.cliente}</dd>
              <dt className="text-slate-600">Inicio</dt><dd className="font-medium text-slate-900">{fechaCorta(v.fechaInicio)}</dd>
              <dt className="text-slate-600">Flete</dt><dd className="font-medium text-slate-900">{enPesos(v.flete)}</dd>
              {v.anticipo !== null && <><dt className="text-slate-600">Anticipo</dt><dd className="font-medium text-slate-900">{enPesos(v.anticipo)}</dd></>}
              {v.manifiesto && <><dt className="text-slate-600">Manifiesto</dt><dd className="font-medium text-slate-900">{v.manifiesto}</dd></>}
            </dl>
          </Tarjeta>
          {v.mensaje && (
            <Tarjeta className="bg-blue-50">
              <p className="text-sm font-bold uppercase tracking-wider text-blue-900">Mensaje de la oficina</p>
              <p className="mt-1 whitespace-pre-wrap text-base text-blue-950">{v.mensaje}</p>
            </Tarjeta>
          )}
          {aviso && <Aviso tipo={aviso.tipo}>{aviso.texto}</Aviso>}
          {v.puedeAgregarSoportes && (
            <BotonGrande icono={<Plus className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'gasto', viajeId: v.id })}>
              Agregar gasto
            </BotonGrande>
          )}
          <h2 className="pt-2 text-xl font-bold text-slate-900">Gastos</h2>
          {v.soportes.length === 0 && <p className="text-base text-slate-700">Todavía no has enviado gastos en este viaje.</p>}
          <ul className="space-y-3">
            {v.soportes.map((s) => (
              <li key={s.id} className="rounded-2xl border border-slate-200 bg-white p-4">
                <div className="flex items-center justify-between gap-2">
                  <span className="text-lg font-bold text-slate-900">{s.categoria ?? 'Gasto'} · {enPesos(s.valorDeclarado)}</span>
                  <EstadoDeSoporte estado={s.estado} />
                </div>
                {s.proveedor && <p className="text-base text-slate-700">{s.proveedor}</p>}
                <p className="text-sm text-slate-600">
                  {s.canal === 'Oficina' ? `Lo cargó la oficina el ${fechaCorta(s.recibidoEn)}` : `Enviado el ${fechaCorta(s.recibidoEn)}`}
                </p>
                {s.estado === 'Aprobado' && s.valorAceptado !== null && s.valorAceptado !== s.valorDeclarado && (
                  <p className="mt-1 text-base font-medium text-emerald-900">Aprobado por {enPesos(s.valorAceptado)}</p>
                )}
                {s.estado === 'Rechazado' && s.motivo && <p className="mt-1 text-base font-medium text-rose-900">Motivo: {s.motivo}</p>}
              </li>
            ))}
          </ul>
          {v.traslados.length > 0 && (
            <>
              <h2 className="pt-2 text-xl font-bold text-slate-900">Giros de la oficina</h2>
              <ul className="space-y-1 text-base text-slate-800">{v.traslados.map((t) => <li key={t}>{t}</li>)}</ul>
            </>
          )}
          <div className="space-y-3 pt-2">
            {v.tieneLiquidacion && (
              <BotonGrande variante="secundario" cargando={descargando} icono={<FileDown className="h-6 w-6" aria-hidden="true" />} onClick={() => void bajarPdf()}>
                Descargar liquidación (PDF)
              </BotonGrande>
            )}
            {v.puedeCerrar && !confirmarCierre && (
              <BotonGrande variante="secundario" onClick={() => setConfirmarCierre(true)}>Ya terminé este viaje</BotonGrande>
            )}
            {confirmarCierre && (
              <Tarjeta className="border-2 border-amber-300">
                <p className="text-lg font-semibold text-slate-900">¿Ya terminaste el viaje y mandaste todos los gastos?</p>
                <p className="mt-1 text-base text-slate-700">La oficina empezará a revisarlo. Si te falta un recibo, todavía lo puedes agregar.</p>
                <div className="mt-3 grid grid-cols-2 gap-3">
                  <BotonGrande variante="secundario" onClick={() => setConfirmarCierre(false)}>No, todavía</BotonGrande>
                  <BotonGrande cargando={cerrar.isPending} onClick={() => cerrar.mutate()}>Sí, terminé</BotonGrande>
                </div>
              </Tarjeta>
            )}
            <BotonGrande variante="secundario" icono={<MessageSquareWarning className="h-6 w-6" aria-hidden="true" />} onClick={() => navegar({ nombre: 'novedad', viajeId: v.id })}>
              Reportar una novedad
            </BotonGrande>
          </div>
        </div>
      )}
    </Pantalla>
  );
}

export function AbrirViaje() {
  const cliente = useQueryClient();
  const enLinea = useEnLinea();
  const vehiculos = useQuery({ queryKey: claves.vehiculos, queryFn: conductorApi.vehiculos });
  const [clave] = useState(() => crypto.randomUUID());
  const [datos, setDatos] = useState({ placa: '', origen: '', destino: '', cliente: '', manifiesto: '' });
  const [flete, setFlete] = useState(0);
  const [anticipo, setAnticipo] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [errores, setErrores] = useState<Record<string, string>>({});
  const [enviando, setEnviando] = useState(false);
  const cambiar = (campo: keyof typeof datos) => (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement>) =>
    setDatos((d) => ({ ...d, [campo]: e.target.value }));

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    setErrores({});
    setEnviando(true);
    try {
      const viaje = await conductorApi.abrirViaje({
        placa: datos.placa, origen: datos.origen.trim(), destino: datos.destino.trim(), cliente: datos.cliente.trim(),
        flete, anticipo: anticipo > 0 ? anticipo : null, manifiesto: datos.manifiesto.trim() || null,
      }, clave);
      await cliente.invalidateQueries({ queryKey: claves.viajes });
      navegar({ nombre: 'viaje', id: viaje.id }, true);
    } catch (err) {
      if (err instanceof ApiError && err.fieldErrors) {
        setErrores(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k.charAt(0).toLowerCase() + k.slice(1), v[0] ?? ''])));
      }
      setError(mensajeDeError(err, 'No se pudo abrir el viaje.'));
    } finally {
      setEnviando(false);
    }
  };

  return (
    <Pantalla titulo="Abrir viaje" volverA={{ nombre: 'inicio' }}>
      {!enLinea && <div className="mb-4"><Aviso tipo="alerta">Para abrir un viaje necesitas señal. Los gastos sí los puedes guardar sin señal.</Aviso></div>}
      <form onSubmit={(e) => void enviar(e)} className="space-y-4" noValidate>
        <div>
          <label htmlFor="placa" className="mb-1.5 block text-xs font-bold uppercase tracking-wider text-slate-600">Placa</label>
          <select id="placa" value={datos.placa} onChange={cambiar('placa')} className="campo px-3 h-14 w-full text-xl" aria-invalid={!!errores.placa}>
            <option value="">Elige la placa</option>
            {vehiculos.data?.map((v) => <option key={v.placa} value={v.placa}>{v.placa} · {v.tipo}</option>)}
          </select>
          {errores.placa && <p className="mt-1 text-sm text-rose-700">{errores.placa}</p>}
        </div>
        <Input label="Origen" value={datos.origen} onChange={cambiar('origen')} className="h-14 text-lg" error={errores.origen} autoCapitalize="characters" />
        <Input label="Destino" value={datos.destino} onChange={cambiar('destino')} className="h-14 text-lg" error={errores.destino} autoCapitalize="characters" />
        <Input label="Cliente" value={datos.cliente} onChange={cambiar('cliente')} className="h-14 text-lg" error={errores.cliente} autoCapitalize="characters" />
        <MoneyInput label="Flete" value={flete} onChange={setFlete} inputMode="numeric" className="h-14 text-xl" error={errores.flete} />
        <MoneyInput label="Anticipo" value={anticipo} onChange={setAnticipo} inputMode="numeric" className="h-14 text-xl" error={errores.anticipo}
          helperText="Lo que te dieron antes de salir. Si no te dieron, déjalo vacío." />
        <Input label="Manifiesto (opcional)" value={datos.manifiesto} onChange={cambiar('manifiesto')} className="h-14 text-lg" error={errores.manifiesto} />
        {error && <Aviso tipo="error">{error}</Aviso>}
        <BotonGrande type="submit" disabled={!enLinea} cargando={enviando}>Abrir viaje</BotonGrande>
      </form>
    </Pantalla>
  );
}
