import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { FileText, AlertTriangle } from 'lucide-react';
import { ApiError } from '../../api/types';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { formatCOP } from '../planillas/utils/money';
import {
  aceptarSoporte,
  listarSoportesViaje,
  NOMBRE_MARCA,
  NOMBRE_TIPO,
  rechazarSoporte,
  type ArchivoSoporte,
  type Soporte,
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
  const esImagenWeb = archivo.contentType === 'image/jpeg' || archivo.contentType === 'image/png';
  return (
    <a href={archivo.url} target="_blank" rel="noopener noreferrer" title={archivo.nombreArchivo} className="block">
      {esImagenWeb ? (
        <img
          src={archivo.url}
          alt={`Foto ${archivo.nombreArchivo}`}
          loading="lazy"
          className={`h-14 w-14 rounded-md object-cover border ${archivo.original ? 'border-slate-200' : 'border-amber-400'}`}
        />
      ) : (
        <span className="flex h-14 w-14 items-center justify-center rounded-md border border-slate-200 bg-slate-50 text-slate-500">
          <FileText className="h-6 w-6" aria-label={`Archivo ${archivo.nombreArchivo}`} />
        </span>
      )}
    </a>
  );
}

const COLOR_ESTADO: Record<Soporte['estado'], string> = {
  Recibido: 'bg-slate-100 text-slate-700',
  Leido: 'bg-blue-50 text-blue-700',
  Aceptado: 'bg-emerald-50 text-emerald-700',
  Rechazado: 'bg-red-50 text-red-700',
};

interface Props {
  viajeId: number;
  puedeRevisar: boolean;
  /** En viajes aprobados o saldados los soportes no se pueden cambiar. */
  bloqueado: boolean;
}

/** Pestaña "Soportes" del detalle del viaje (bloque 8). */
export function SoportesViaje({ viajeId, puedeRevisar, bloqueado }: Props) {
  const clave = ['viajes', 'soportes', viajeId];
  const queryClient = useQueryClient();
  const { data, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => listarSoportesViaje(viajeId) });
  const [accion, setAccion] = useState<{ tipo: 'aceptar' | 'rechazar'; soporte: Soporte } | null>(null);
  const [errorAccion, setErrorAccion] = useState<string | null>(null);

  const terminar = () => {
    setAccion(null);
    void queryClient.invalidateQueries({ queryKey: clave });
  };

  if (isLoading) return <p className="p-4 text-center text-slate-500">Cargando soportes…</p>;
  if (error || !data) return <Alert variant="error">{textoError(error)}</Alert>;

  const diferencia = data.totalPlanilla !== null ? data.totalAceptado - data.totalPlanilla : null;

  return (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-3" data-testid="totales-soportes">
        <div className="bg-white border border-slate-200 rounded-xl p-4">
          <p className="text-xs uppercase text-slate-500">Σ soportes aceptados</p>
          <p className="font-semibold font-mono">{formatCOP(data.totalAceptado)}</p>
        </div>
        <div className="bg-white border border-slate-200 rounded-xl p-4">
          <p className="text-xs uppercase text-slate-500">Total de la planilla</p>
          <p className="font-semibold font-mono">{data.totalPlanilla !== null ? formatCOP(data.totalPlanilla) : 'Sin planilla'}</p>
        </div>
        <div className="bg-white border border-slate-200 rounded-xl p-4">
          <p className="text-xs uppercase text-slate-500">Diferencia</p>
          <p className={`font-semibold font-mono ${diferencia !== null && diferencia !== 0 ? 'text-amber-700' : ''}`}>
            {diferencia !== null ? formatCOP(diferencia) : '—'}
          </p>
        </div>
      </div>
      <p className="text-xs text-slate-500">
        Solo informativo: en esta fase el saldo del viaje se sigue calculando con la planilla menos los traslados.
      </p>

      {errorAccion && (
        <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
          {errorAccion}
        </Alert>
      )}

      {accion && (
        <DialogoRevision
          tipo={accion.tipo}
          soporte={accion.soporte}
          onCerrar={() => setAccion(null)}
          onHecho={terminar}
          onError={setErrorAccion}
        />
      )}

      <div className="bg-white border border-slate-200 rounded-xl overflow-x-auto">
        <table className="min-w-full text-xs">
          <thead className="bg-slate-50 text-left uppercase text-slate-500">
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
          <tbody className="divide-y divide-slate-100">
            {data.soportes.length === 0 && (
              <tr>
                <td colSpan={8} className="px-3 py-6 text-center text-slate-500">
                  El conductor todavía no ha enviado soportes para este viaje.
                </td>
              </tr>
            )}
            {data.soportes.map((s) => (
              <tr key={s.id} data-testid={`soporte-${s.id}`}>
                <td className="px-3 py-2">
                  <div className="flex gap-1">
                    {s.archivos.map((a) => (
                      <Miniatura key={a.id} archivo={a} />
                    ))}
                  </div>
                </td>
                <td className="px-3 py-2">
                  <p className="font-medium">{NOMBRE_TIPO[s.tipo]}</p>
                  {s.numeroFactura && <p className="text-slate-500">N.º {s.numeroFactura}</p>}
                  {s.fechaFactura && <p className="text-slate-500">{s.fechaFactura}</p>}
                </td>
                <td className="px-3 py-2 font-mono">{formatCOP(s.valorConductor)}</td>
                <td className="px-3 py-2 font-mono">
                  {s.valorLeido !== null ? formatCOP(s.valorLeido) : '—'}
                  <p className="font-sans text-slate-500">{s.fuenteLectura !== 'Ninguna' ? `por ${s.fuenteLectura}` : 'sin lectura'}</p>
                </td>
                <td className="px-3 py-2">
                  {s.nombreProveedor ?? '—'}
                  {s.nitProveedor && (
                    <p className="text-slate-500 font-mono">
                      NIT {s.nitProveedor}
                      {s.dvProveedor ? `-${s.dvProveedor}` : ''}
                    </p>
                  )}
                </td>
                <td className="px-3 py-2">
                  <span className={`inline-block rounded px-2 py-0.5 font-semibold ${COLOR_ESTADO[s.estado]}`}>{s.estado}</span>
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
                  {puedeRevisar && !bloqueado && s.estado !== 'Recibido' && (
                    <>
                      <Button size="sm" variant="success" onClick={() => setAccion({ tipo: 'aceptar', soporte: s })}>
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
  const distintoDelLeido = soporte.valorLeido === null || valor !== soporte.valorLeido;

  const mutacion = useMutation({
    mutationFn: () =>
      tipo === 'aceptar'
        ? aceptarSoporte(soporte.id, {
            // Si no cambió, se omite: el servidor toma el valor leído.
            valorAceptado: distintoDelLeido ? valor : null,
            justificacion: distintoDelLeido ? justificacion.trim() : null,
            version: soporte.version,
          })
        : rechazarSoporte(soporte.id, { motivo: motivo.trim(), version: soporte.version }),
    onSuccess: onHecho,
    onError: (e) => onError(textoError(e)),
  });

  const enviar = (e: FormEvent) => {
    e.preventDefault();
    mutacion.mutate();
  };

  const listo = tipo === 'aceptar' ? !distintoDelLeido || justificacion.trim().length > 0 : motivo.trim().length > 0;

  return (
    <form onSubmit={enviar} className="bg-white border border-slate-200 rounded-xl p-4 space-y-3" aria-label={tipo === 'aceptar' ? 'Aceptar soporte' : 'Rechazar soporte'}>
      <h4 className="font-bold text-slate-900">
        {tipo === 'aceptar' ? 'Aceptar' : 'Rechazar'} {NOMBRE_TIPO[soporte.tipo].toLowerCase()} de {formatCOP(soporte.valorConductor)}
      </h4>
      {tipo === 'aceptar' ? (
        <>
          <MoneyInput label="Valor aceptado" value={valor} onChange={setValor} />
          {distintoDelLeido && (
            <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
              Justificación (obligatoria si el valor no es el leído)
              <textarea
                value={justificacion}
                onChange={(e) => setJustificacion(e.target.value)}
                maxLength={300}
                rows={2}
                className="mt-1.5 rounded-xl border border-slate-200 px-3 py-2 text-sm normal-case font-normal"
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
            className="mt-1.5 rounded-xl border border-slate-200 px-3 py-2 text-sm normal-case font-normal"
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
