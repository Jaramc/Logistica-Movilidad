import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { ShieldCheck } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { EstadoVacio, Esqueleto } from '../../components/ui/Estados';
import { Input } from '../../components/ui/Input';
import { Presencia } from '../../components/ui/Presencia';
import { listarSoportesViaje } from '../soportes/soportesApi';
import { decidirAlerta, listarAlertas, NOMBRE_ALERTA, type AlertaViaje } from './alertasApi';
import { SemaforoViaje } from './SemaforoViaje';

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

const fechaHora = (iso: string) =>
  new Date(iso).toLocaleString('es-CO', { dateStyle: 'short', timeStyle: 'short', timeZone: 'America/Bogota' });

interface Props {
  viajeId: number;
  /** Revisor o Administrador: puede decidir. */
  puedeDecidir: boolean;
  /** Solo un Administrador acepta una roja. */
  esAdministrador: boolean;
  onCambio: () => void;
}

/** Pestaña Alertas (fase 3): nivel, detalle, soporte relacionado, estado y decisión. */
export function AlertasViaje({ viajeId, puedeDecidir, esAdministrador, onCambio }: Props) {
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const clave = ['viajes', 'alertas', viajeId];
  const { data, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => listarAlertas(viajeId) });
  const { data: soportes } = useQuery({ queryKey: ['soportes', viajeId], queryFn: () => listarSoportesViaje(viajeId) });
  const [decidiendo, setDecidiendo] = useState<{ alerta: AlertaViaje; decision: 'Aceptar' | 'Rechazar' } | null>(null);

  if (isLoading) return <Esqueleto texto="Cargando alertas…" lineas={6} />;
  if (error || !data) return <Alert variant="error">{textoError(error)}</Alert>;

  const fotoDe = (soporteId: number) => soportes?.soportes.find((s) => s.id === soporteId)?.archivos[0]?.url;

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-3">
        <SemaforoViaje semaforo={data.semaforo} abiertas={data.alertasAbiertas} />
        <span className="text-sm text-slate-600">
          {data.alertasAbiertas === 0 ? 'Sin alertas abiertas.' : `${data.alertasAbiertas} ${data.alertasAbiertas === 1 ? 'alerta abierta' : 'alertas abiertas'} por decidir.`}
        </span>
      </div>

      {data.alertas.length === 0 && (
        <div className="tarjeta">
          <EstadoVacio icono={ShieldCheck} titulo="Este viaje no tiene alertas." />
        </div>
      )}

      <ul className="space-y-3">
        {data.alertas.map((a) => {
          const resuelta = a.estado === 'Resuelta';
          const foto = a.soporteId !== null ? fotoDe(a.soporteId) : undefined;
          return (
            <li
              key={a.id}
              aria-label={`Alerta ${a.codigo}`}
              className={`tarjeta tarjeta-viva p-4 space-y-2 ${resuelta ? 'bg-slate-50 shadow-none' : a.nivel === 'Roja' ? 'border-rose-300' : 'border-amber-300'}`}
            >
              <div className="flex flex-wrap items-center gap-2">
                <span
                  className={`rounded px-2 py-0.5 text-xs font-bold ${a.nivel === 'Roja' ? 'bg-rose-100 text-rose-800' : 'bg-amber-100 text-amber-900'}`}
                >
                  {a.nivel}
                </span>
                <span className="font-mono text-xs text-texto-suave">{a.codigo}</span>
                <span className="font-semibold text-slate-800 text-sm">{NOMBRE_ALERTA[a.codigo] ?? a.codigo}</span>
                <span className="ml-auto text-xs font-semibold uppercase text-texto-suave">{a.estado}</span>
              </div>
              <p className="text-sm text-slate-700">{a.detalle}</p>
              {a.soporteId !== null && (
                <p className="text-xs">
                  {foto ? (
                    <a href={foto} target="_blank" rel="noopener noreferrer" className="text-blue-700 underline">
                      Ver la foto del soporte #{a.soporteId}
                    </a>
                  ) : (
                    <span className="text-texto-suave">Soporte #{a.soporteId}</span>
                  )}
                </p>
              )}
              {a.decididaEn && (
                <p className="text-xs text-slate-600">
                  {a.estado === 'Resuelta' ? 'Antes de resolverse: ' : ''}
                  Decidida por {a.decididaPorNombre ?? 'alguien'} el {fechaHora(a.decididaEn)}: “{a.comentario}”
                </p>
              )}
              {puedeDecidir && !resuelta && (
                <div className="flex flex-wrap gap-2">
                  {(a.nivel === 'Amarilla' || esAdministrador) && (
                    <Button size="sm" variant="outline" onClick={() => setDecidiendo({ alerta: a, decision: 'Aceptar' })}>
                      Aceptar
                    </Button>
                  )}
                  <Button size="sm" variant="outline" onClick={() => setDecidiendo({ alerta: a, decision: 'Rechazar' })}>
                    Rechazar
                  </Button>
                  {a.nivel === 'Roja' && !esAdministrador && (
                    <span className="text-xs text-texto-suave self-center">Una alerta roja solo la acepta un Administrador.</span>
                  )}
                </div>
              )}
              <Presencia abierto={decidiendo?.alerta.id === a.id}>
                {decidiendo?.alerta.id === a.id && <FormularioDecision
                  key={decidiendo.decision}
                  viajeId={viajeId}
                  alerta={a}
                  decision={decidiendo.decision}
                  onCerrar={() => setDecidiendo(null)}
                  onDecidida={() => {
                    setDecidiendo(null);
                    avisar('Decisión guardada');
                    void queryClient.invalidateQueries({ queryKey: clave });
                    onCambio();
                  }}
                />}
              </Presencia>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

function FormularioDecision({
  viajeId,
  alerta,
  decision,
  onCerrar,
  onDecidida,
}: {
  viajeId: number;
  alerta: AlertaViaje;
  decision: 'Aceptar' | 'Rechazar';
  onCerrar: () => void;
  onDecidida: () => void;
}) {
  const [comentario, setComentario] = useState('');
  const [error, setError] = useState<string | null>(null);
  const mutacion = useMutation({
    mutationFn: () => decidirAlerta(viajeId, alerta.id, { decision, comentario: comentario.trim(), version: alerta.version }),
    onSuccess: onDecidida,
    onError: (e) => setError(textoError(e)),
  });
  return (
    <div className="bg-slate-50 border border-slate-200 rounded-lg p-3 space-y-2">
      <p className="text-xs text-slate-600">
        {decision === 'Aceptar' ? 'Aceptar: “lo reviso y lo doy por bueno”.' : 'Rechazar: “es un problema real”. No rechaza el soporte.'}
      </p>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <Input label="Comentario" value={comentario} onChange={(e) => setComentario(e.target.value)} maxLength={500} />
      <div className="flex justify-end gap-2">
        <Button size="sm" variant="ghost" onClick={onCerrar}>
          Cancelar
        </Button>
        <Button
          size="sm"
          variant={decision === 'Aceptar' ? 'success' : 'danger'}
          isLoading={mutacion.isPending}
          disabled={!comentario.trim()}
          onClick={() => mutacion.mutate()}
        >
          {decision === 'Aceptar' ? 'Confirmar: aceptar' : 'Confirmar: rechazar'}
        </Button>
      </div>
    </div>
  );
}
