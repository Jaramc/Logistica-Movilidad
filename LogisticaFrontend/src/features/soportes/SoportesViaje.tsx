import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { FileText, AlertTriangle, ReceiptText, Plus, Building2, Smartphone } from 'lucide-react';
import { ApiError } from '../../api/types';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { Contador } from '../../components/ui/Contador';
import { Esqueleto, FilaVacia, Pastilla, type Tono } from '../../components/ui/Estados';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { Presencia } from '../../components/ui/Presencia';
import { Input } from '../../components/ui/Input';
import { hoyLocalISO } from '../../lib/fechas';
import { formatCOP } from '../planillas/utils/money';
import { AgregarSoportes } from './AgregarSoportes';
import {
  aceptarSoporte,
  borrarSoporte,
  CANALES,
  editarCarga,
  canalDe,
  etiquetaCarga,
  NOMBRE_CANAL_SOPORTE,
  type CanalSoporte,
  listarSoportesViaje,
  NOMBRE_CANAL,
  NOMBRE_MARCA,
  NOMBRE_TIPO,
  rechazarSoporte,
  TIPOS,
  type ArchivoSoporte,
  type CanalRecepcion,
  type Soporte,
  type TipoSoporte,
} from './soportesApi';

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

const fechaHora = (iso: string | null) =>
  iso ? new Date(iso).toLocaleString('es-CO', { dateStyle: 'short', timeStyle: 'short' }) : '';

function Miniatura({ archivo }: { archivo: ArchivoSoporte }) {
  const esImagenWeb = archivo.contentType === 'image/jpeg' || archivo.contentType === 'image/png' || archivo.contentType === 'image/webp';
  return (
    <a href={archivo.url} target="_blank" rel="noopener noreferrer" title={archivo.nombreArchivo} className="block rounded-md transition-transform hover:scale-105">
      {esImagenWeb ? (
        <img
          src={archivo.url}
          alt={`Foto ${archivo.nombreArchivo}`}
          loading="lazy"
          className={`h-14 w-14 rounded-md object-cover border ${archivo.original ? 'border-slate-200' : 'border-amber-400'}`}
        />
      ) : (
        <span className="flex h-14 w-14 items-center justify-center rounded-md border border-slate-200 bg-slate-50 text-texto-suave">
          <FileText className="h-6 w-6" aria-label={`Archivo ${archivo.nombreArchivo}`} />
        </span>
      )}
    </a>
  );
}

const TONO_ESTADO: Record<Soporte['estado'], Tono> = { Recibido: 'neutro', Leido: 'azul', Aceptado: 'verde', Rechazado: 'rojo' };

interface Props {
  viajeId: number;
  puedeRevisar: boolean;
  /** En viajes aprobados o saldados los soportes no se pueden cambiar. */
  bloqueado: boolean;
  /** El viaje se liquida con soportes: la oficina puede cargarlos. */
  aceptaCarga?: boolean;
}

type FiltroOrigen = '' | CanalSoporte;
type Accion = { tipo: 'aceptar' | 'rechazar' | 'corregir' | 'borrar'; soporte: Soporte };
const AVISO_HECHO: Record<Accion['tipo'], string> = {
  aceptar: 'Soporte sumado al viaje',
  rechazar: 'Rechazo guardado',
  corregir: 'Soporte corregido',
  borrar: 'Soporte borrado',
};

/** Pestaña "Soportes" del detalle del viaje (bloque 8). */
export function SoportesViaje({ viajeId, puedeRevisar, bloqueado, aceptaCarga = false }: Props) {
  const clave = ['viajes', 'soportes', viajeId];
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const { data, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => listarSoportesViaje(viajeId) });
  const [accion, setAccion] = useState<Accion | null>(null);
  const [errorAccion, setErrorAccion] = useState<string | null>(null);
  const [mostrarCarga, setMostrarCarga] = useState(false);
  const [filtroOrigen, setFiltroOrigen] = useState<FiltroOrigen>('');
  const [filtroCanal, setFiltroCanal] = useState<CanalRecepcion | ''>('');

  const refrescar = () => {
    void queryClient.invalidateQueries({ queryKey: clave });
    void queryClient.invalidateQueries({ queryKey: ['viajes', 'detalle', viajeId] });
  };
  const terminar = () => {
    if (accion) avisar(AVISO_HECHO[accion.tipo]);
    setAccion(null);
    refrescar();
  };

  if (isLoading) return <Esqueleto texto="Cargando soportes…" lineas={6} />;
  if (error || !data) return <Alert variant="error">{textoError(error)}</Alert>;

  const diferencia = data.totalPlanilla !== null ? data.totalAceptado - data.totalPlanilla : null;
  const hayDeLaOficina = data.soportes.some((s) => s.origen === 'CargadoPorOficina');
  const canales = new Set(data.soportes.map(canalDe));
  const visibles = data.soportes.filter(
    (s) =>
      (filtroOrigen === '' || canalDe(s) === filtroOrigen) &&
      (filtroCanal === '' || s.canalRecepcion === filtroCanal),
  );
  const puedeCargar = puedeRevisar && aceptaCarga && !bloqueado;

  return (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-3" data-testid="totales-soportes">
        <div className="tarjeta p-4">
          <p className="text-xs uppercase text-texto-suave">Σ soportes aceptados</p>
          <p className="font-semibold font-mono"><Contador valor={data.totalAceptado} /></p>
        </div>
        <div className="tarjeta p-4">
          <p className="text-xs uppercase text-texto-suave">Total de la planilla</p>
          <p className="font-semibold font-mono">{data.totalPlanilla !== null ? formatCOP(data.totalPlanilla) : 'Sin planilla'}</p>
        </div>
        <div className="tarjeta p-4">
          <p className="text-xs uppercase text-texto-suave">Diferencia</p>
          <p className={`font-semibold font-mono transition-colors ${diferencia !== null && diferencia !== 0 ? 'text-amber-700' : ''}`}>
            {diferencia !== null ? <Contador valor={diferencia} /> : '—'}
          </p>
        </div>
      </div>
      <p className="text-xs text-texto-suave">
        Solo informativo: en esta fase el saldo del viaje se sigue calculando con la planilla menos los traslados.
      </p>

      {errorAccion && (
        <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
          {errorAccion}
        </Alert>
      )}

      <div className="flex flex-wrap items-end justify-between gap-3">
        {(hayDeLaOficina || puedeCargar || canales.size > 1) && (
          <div className="flex flex-wrap items-end gap-3" role="search" aria-label="Filtros de soportes">
            <label className="flex flex-col text-xs font-medium text-slate-600">
              Origen
              <select aria-label="Filtrar por origen" value={filtroOrigen} onChange={(e) => setFiltroOrigen(e.target.value as FiltroOrigen)} className="mt-1 campo px-2 py-1 text-sm">
                <option value="">Todos</option>
                {(Object.keys(NOMBRE_CANAL_SOPORTE) as CanalSoporte[]).map((c) => (
                  <option key={c} value={c}>
                    {NOMBRE_CANAL_SOPORTE[c]}
                  </option>
                ))}
              </select>
            </label>
            <label className="flex flex-col text-xs font-medium text-slate-600">
              Canal
              <select aria-label="Filtrar por canal" value={filtroCanal} onChange={(e) => setFiltroCanal(e.target.value as CanalRecepcion | '')} className="mt-1 campo px-2 py-1 text-sm">
                <option value="">Todos</option>
                {CANALES.map((c) => (
                  <option key={c} value={c}>
                    {NOMBRE_CANAL[c]}
                  </option>
                ))}
              </select>
            </label>
          </div>
        )}
        {puedeCargar && (
          <Button leftIcon={<Plus className="h-4 w-4" aria-hidden="true" />} aria-expanded={mostrarCarga} onClick={() => setMostrarCarga((v) => !v)}>
            Agregar soportes
          </Button>
        )}
      </div>

      <Presencia abierto={mostrarCarga}>
        {mostrarCarga && <AgregarSoportes viajeId={viajeId} onCerrar={() => setMostrarCarga(false)} onCargado={refrescar} />}
      </Presencia>

      <Presencia abierto={accion !== null}>
        {accion && (accion.tipo === 'aceptar' || accion.tipo === 'rechazar') && <DialogoRevision
          // Uno por soporte: al pasar de uno a otro no arrastra el valor ni el motivo del anterior.
          key={`${accion.tipo}-${accion.soporte.id}`}
          tipo={accion.tipo}
          soporte={accion.soporte}
          onCerrar={() => setAccion(null)}
          onHecho={terminar}
          onError={setErrorAccion}
        />}
        {accion && (accion.tipo === 'corregir' || accion.tipo === 'borrar') && <DialogoCarga
          key={`${accion.tipo}-${accion.soporte.id}`}
          tipo={accion.tipo}
          soporte={accion.soporte}
          onCerrar={() => setAccion(null)}
          onHecho={terminar}
          onError={setErrorAccion}
        />}
      </Presencia>

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-xs">
          <thead className="bg-slate-50 text-left uppercase text-texto-suave">
            <tr>
              <th className="px-3 py-2">Foto</th>
              <th className="px-3 py-2">Tipo</th>
              <th className="px-3 py-2">Valor del conductor</th>
              <th className="px-3 py-2">Valor leído</th>
              <th className="px-3 py-2">Proveedor</th>
              <th className="px-3 py-2">Estado</th>
              <th className="px-3 py-2">Marcas</th>
              <th className="px-3 py-2" />
            </tr>
          </thead>
          <tbody className="filas">
            {data.soportes.length === 0 && (
              <FilaVacia columnas={8} icono={ReceiptText} titulo="Este viaje todavía no tiene soportes.">
                {puedeCargar
                  ? 'Aparecen aquí cuando el conductor los envía desde la app o cuando la oficina los carga con "Agregar soportes".'
                  : 'Cuando el conductor los envíe desde la app, aparecerán aquí con su foto y el valor leído.'}
              </FilaVacia>
            )}
            {data.soportes.length > 0 && visibles.length === 0 && (
              <FilaVacia columnas={8} icono={ReceiptText} titulo="Ningún soporte coincide con los filtros." />
            )}
            {visibles.map((s) => (
              <tr key={s.id} data-testid={`soporte-${s.id}`}>
                <td className="px-3 py-2">
                  <div className="flex gap-1">
                    {s.archivos.map((a) => (
                      <Miniatura key={a.id} archivo={a} />
                    ))}
                  </div>
                </td>
                <td className="px-3 py-2">
                  {s.origen === 'CargadoPorOficina' && (
                    <p
                      className="mb-1 inline-flex items-center gap-1 rounded-full bg-amber-50 px-2 py-0.5 text-[11px] font-medium text-amber-800"
                      title={`Lo cargó ${s.cargadoPor ?? 'la oficina'} el ${fechaHora(s.cargadoEn ?? null)}${s.notaCarga ? ` · ${s.notaCarga}` : ''}`}
                    >
                      <Building2 className="h-3 w-3" aria-hidden="true" />
                      {etiquetaCarga(s.canalRecepcion)}
                    </p>
                  )}
                  {s.origen !== 'CargadoPorOficina' && (
                    <p
                      className={`mb-1 inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-medium ${
                        canalDe(s) === 'App' ? 'bg-blue-50 text-blue-800' : 'bg-slate-100 text-slate-600'
                      }`}
                    >
                      {canalDe(s) === 'App' && <Smartphone className="h-3 w-3" aria-hidden="true" />}
                      {NOMBRE_CANAL_SOPORTE[canalDe(s)]}
                    </p>
                  )}
                  <p className="font-medium">{NOMBRE_TIPO[s.tipo]}</p>
                  {s.numeroFactura && <p className="text-texto-suave">N.º {s.numeroFactura}</p>}
                  {s.fechaFactura && <p className="text-texto-suave">{s.fechaFactura}</p>}
                </td>
                <td className="px-3 py-2 font-mono">{formatCOP(s.valorConductor)}</td>
                <td className="px-3 py-2 font-mono">
                  {s.valorLeido !== null ? formatCOP(s.valorLeido) : '—'}
                  <p className="font-sans text-texto-suave">{s.fuenteLectura !== 'Ninguna' ? `por ${s.fuenteLectura}` : 'sin lectura'}</p>
                </td>
                <td className="px-3 py-2">
                  {s.nombreProveedor ?? '—'}
                  {s.nitProveedor && (
                    <p className="text-texto-suave font-mono">
                      NIT {s.nitProveedor}
                      {s.dvProveedor ? `-${s.dvProveedor}` : ''}
                    </p>
                  )}
                </td>
                <td className="px-3 py-2">
                  <Pastilla tono={TONO_ESTADO[s.estado]}>{s.estado}</Pastilla>
                  {s.estado === 'Aceptado' && (
                    <p className="mt-1 text-slate-600">
                      {formatCOP(s.valorAceptado ?? 0)} · {s.aceptadoPor} · {fechaHora(s.aceptadoEn)}
                      {s.justificacionAceptacion && <span className="block italic">“{s.justificacionAceptacion}”</span>}
                    </p>
                  )}
                  {s.estado === 'Rechazado' && (
                    <p className="mt-1 text-slate-600">
                      {s.motivoRechazo} · {s.rechazadoPor} · {fechaHora(s.rechazadoEn)}
                    </p>
                  )}
                </td>
                <td className="px-3 py-2">
                  <ul className="space-y-1">
                    {s.editadoDespuesDeEnviar && (
                      <li className="flex items-center gap-1 text-amber-700" title="El conductor cambió el soporte después de enviarlo; manda la copia original.">
                        <AlertTriangle className="h-3 w-3" /> Editado después de enviar
                      </li>
                    )}
                    {s.editadoTrasAprobacion && (
                      <li className="flex items-center gap-1 text-amber-700" title="El viaje ya estaba aprobado: los archivos nuevos son solo evidencia y no cambian el saldo.">
                        <AlertTriangle className="h-3 w-3" /> Editado con el viaje aprobado
                      </li>
                    )}
                    {s.marcas.map((m, i) => (
                      <li key={`${m.tipo}-${i}`} className="text-amber-700" title={m.detalle}>
                        {NOMBRE_MARCA[m.tipo] ?? m.tipo}
                      </li>
                    ))}
                  </ul>
                </td>
                <td className="px-3 py-2 whitespace-nowrap space-x-1">
                  {puedeRevisar && !bloqueado && s.estado === 'Recibido' && s.puedeCorregirCarga && (
                    <>
                      <Button size="sm" variant="outline" onClick={() => setAccion({ tipo: 'corregir', soporte: s })}>
                        Corregir
                      </Button>
                      <Button size="sm" variant="danger" onClick={() => setAccion({ tipo: 'borrar', soporte: s })}>
                        Borrar
                      </Button>
                    </>
                  )}
                  {puedeRevisar && !bloqueado && s.estado !== 'Recibido' && (
                    <>
                      <Button
                        size="sm"
                        variant="success"
                        disabled={s.cargadoPorUsted && !data.permitirAprobarLoCargado}
                        title={s.cargadoPorUsted ? 'Usted cargó este soporte: debe aceptarlo otra persona.' : undefined}
                        onClick={() => setAccion({ tipo: 'aceptar', soporte: s })}
                      >
                        Aceptar
                      </Button>
                      <Button size="sm" variant="danger" onClick={() => setAccion({ tipo: 'rechazar', soporte: s })}>
                        Rechazar
                      </Button>
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

interface DialogoProps {
  tipo: 'aceptar' | 'rechazar';
  soporte: Soporte;
  onCerrar: () => void;
  onHecho: () => void;
  onError: (mensaje: string) => void;
}

function DialogoRevision({ tipo, soporte, onCerrar, onHecho, onError }: DialogoProps) {
  const [valor, setValor] = useState<number>(soporte.valorLeido ?? soporte.valorConductor);
  const [justificacion, setJustificacion] = useState('');
  const [motivo, setMotivo] = useState('');
  const [justificacionPropia, setJustificacionPropia] = useState('');
  const distintoDelLeido = soporte.valorLeido === null || valor !== soporte.valorLeido;
  const propio = tipo === 'aceptar' && !!soporte.cargadoPorUsted;

  const mutacion = useMutation({
    mutationFn: () =>
      tipo === 'aceptar'
        ? aceptarSoporte(soporte.id, {
            // Si no cambió, se omite: el servidor toma el valor leído.
            valorAceptado: distintoDelLeido ? valor : null,
            justificacion: distintoDelLeido ? justificacion.trim() : null,
            version: soporte.version,
            ...(propio ? { justificacionCargaPropia: justificacionPropia.trim() } : {}),
          })
        : rechazarSoporte(soporte.id, { motivo: motivo.trim(), version: soporte.version }),
    onSuccess: onHecho,
    onError: (e) => onError(textoError(e)),
  });

  const enviar = (e: FormEvent) => {
    e.preventDefault();
    mutacion.mutate();
  };

  const listo =
    tipo === 'aceptar'
      ? (!distintoDelLeido || justificacion.trim().length > 0) && (!propio || justificacionPropia.trim().length > 0)
      : motivo.trim().length > 0;

  return (
    <form onSubmit={enviar} className="tarjeta p-4 space-y-3" aria-label={tipo === 'aceptar' ? 'Aceptar soporte' : 'Rechazar soporte'}>
      <h4 className="font-bold text-slate-900">
        {tipo === 'aceptar' ? 'Aceptar' : 'Rechazar'} {NOMBRE_TIPO[soporte.tipo].toLowerCase()} de {formatCOP(soporte.valorConductor)}
      </h4>
      {tipo === 'aceptar' ? (
        <>
          <MoneyInput label="Valor aceptado" value={valor} onChange={setValor} />
          {propio && (
            <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
              Usted cargó este soporte: escriba por qué lo acepta usted mismo (queda en la auditoría)
              <textarea
                value={justificacionPropia}
                onChange={(e) => setJustificacionPropia(e.target.value)}
                maxLength={300}
                rows={2}
                className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal"
              />
            </label>
          )}
          {distintoDelLeido && (
            <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
              Justificación (obligatoria si el valor no es el leído)
              <textarea
                value={justificacion}
                onChange={(e) => setJustificacion(e.target.value)}
                maxLength={300}
                rows={2}
                className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal"
              />
            </label>
          )}
        </>
      ) : (
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Motivo del rechazo (lo verá el conductor)
          <textarea
            value={motivo}
            onChange={(e) => setMotivo(e.target.value)}
            maxLength={300}
            rows={2}
            className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal"
          />
        </label>
      )}
      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" size="sm" onClick={onCerrar}>
          Cancelar
        </Button>
        <Button type="submit" size="sm" variant={tipo === 'aceptar' ? 'success' : 'danger'} disabled={!listo} isLoading={mutacion.isPending}>
          {tipo === 'aceptar' ? 'Confirmar aceptación' : 'Confirmar rechazo'}
        </Button>
      </div>
    </form>
  );
}

interface DialogoCargaProps {
  tipo: 'corregir' | 'borrar';
  soporte: Soporte;
  onCerrar: () => void;
  onHecho: () => void;
  onError: (mensaje: string) => void;
}

/** Corregir lo que escribió la oficina, o borrar el soporte, mientras no se haya leído. */
function DialogoCarga({ tipo, soporte, onCerrar, onHecho, onError }: DialogoCargaProps) {
  const [tipoSoporte, setTipoSoporte] = useState<TipoSoporte>(soporte.tipo);
  const [valor, setValor] = useState(soporte.valorConductor);
  const [fecha, setFecha] = useState(soporte.fechaAproximada ?? '');
  const [canal, setCanal] = useState<CanalRecepcion>(soporte.canalRecepcion ?? 'WhatsApp');
  const [nota, setNota] = useState(soporte.notaCarga ?? '');
  const [motivo, setMotivo] = useState('');

  const mutacion = useMutation({
    mutationFn: () =>
      tipo === 'corregir'
        ? editarCarga(soporte.id, {
            tipo: tipoSoporte,
            categoria: soporte.categoriaConductor,
            valorDeclarado: valor,
            fechaAproximada: fecha || null,
            canal,
            nota: nota.trim() || null,
            nombreVendedor: soporte.nombreVendedor,
            documentoVendedor: soporte.documentoVendedor,
            celularVendedor: soporte.celularVendedor,
            version: soporte.version,
          }).then(() => undefined)
        : borrarSoporte(soporte.id, { motivo: motivo.trim() || null, version: soporte.version }).then(() => undefined),
    onSuccess: onHecho,
    onError: (e) => onError(textoError(e)),
  });

  const enviar = (e: FormEvent) => {
    e.preventDefault();
    mutacion.mutate();
  };

  return (
    <form onSubmit={enviar} className="tarjeta p-4 space-y-3" aria-label={tipo === 'corregir' ? 'Corregir soporte' : 'Borrar soporte'}>
      <h4 className="font-bold text-slate-900">
        {tipo === 'corregir' ? 'Corregir' : 'Borrar'} {NOMBRE_TIPO[soporte.tipo].toLowerCase()} de {formatCOP(soporte.valorConductor)}
      </h4>
      {tipo === 'corregir' ? (
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
            Tipo
            <select value={tipoSoporte} onChange={(e) => setTipoSoporte(e.target.value as TipoSoporte)} className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal">
              {TIPOS.map((t) => (
                <option key={t} value={t}>
                  {NOMBRE_TIPO[t]}
                </option>
              ))}
            </select>
          </label>
          <MoneyInput label="Valor que declaró el conductor" value={valor} onChange={setValor} />
          <Input label="Fecha del gasto (aproximada)" type="date" value={fecha} max={hoyLocalISO()} onChange={(e) => setFecha(e.target.value)} />
          <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
            ¿Cómo llegó?
            <select value={canal} onChange={(e) => setCanal(e.target.value as CanalRecepcion)} className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal">
              {CANALES.map((c) => (
                <option key={c} value={c}>
                  {NOMBRE_CANAL[c]}
                </option>
              ))}
            </select>
          </label>
          <Input label="Nota" value={nota} maxLength={300} onChange={(e) => setNota(e.target.value)} />
        </div>
      ) : (
        <>
          <p className="text-sm text-slate-700">
            El soporte sale del viaje y no se compara con los demás. Queda registro en la auditoría. Solo se puede mientras no se haya leído.
          </p>
          <Input label="Motivo (opcional)" value={motivo} maxLength={200} onChange={(e) => setMotivo(e.target.value)} />
        </>
      )}
      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" size="sm" onClick={onCerrar}>
          Cancelar
        </Button>
        <Button type="submit" size="sm" variant={tipo === 'borrar' ? 'danger' : 'primary'} disabled={tipo === 'corregir' && !(valor > 0)} isLoading={mutacion.isPending}>
          {tipo === 'corregir' ? 'Guardar corrección' : 'Confirmar borrado'}
        </Button>
      </div>
    </form>
  );
}
