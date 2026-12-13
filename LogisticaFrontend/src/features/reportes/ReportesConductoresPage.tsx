import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { MessageSquareWarning } from 'lucide-react';
import { useConSalida } from '../../lib/movimiento';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { EstadoVacio, Esqueleto } from '../../components/ui/Estados';
import { useSesion } from '../auth/sesionContext';
import { formatCOP } from '../planillas/utils/money';
import { listarReportes, responderReporte, type EstadoReporte, type ReporteConductor } from './reportesApi';

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

const NINGUNO: ReporteConductor[] = [];
const NOMBRE_TIPO: Record<ReporteConductor['tipo'], string> = { TrasladoFaltante: 'Traslado faltante', Otro: 'Otro' };

/** Reportes que los conductores envían desde la app (bloque 8): pendientes primero; responder los marca atendidos. */
export function ReportesConductoresPage() {
  const { usuario } = useSesion();
  const puedeResponder = usuario?.roles.some((r) => r === 'Administrador' || r === 'Revisor') ?? false;
  const [estado, setEstado] = useState<EstadoReporte | 'Todos'>('Pendiente');
  const clave = ['reportes-conductores', estado];
  const { data: reportes = NINGUNO, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => listarReportes(estado) });
  const filas = useConSalida(reportes, (r) => r.id);

  return (
    <div className="max-w-6xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 className="text-2xl font-bold text-slate-900">Reportes de conductores</h2>
          <p className="text-sm text-texto-suave">La respuesta le llega al conductor en la app en el siguiente ciclo de sincronización.</p>
        </div>
        <label className="flex flex-col text-xs font-medium text-slate-600">
          Mostrar
          <select
            value={estado}
            onChange={(e) => setEstado(e.target.value as EstadoReporte | 'Todos')}
            className="mt-1 campo px-2 py-1 text-sm"
          >
            <option value="Pendiente">Pendientes</option>
            <option value="Atendido">Atendidos</option>
            <option value="Todos">Todos</option>
          </select>
        </label>
      </div>

      {error && <Alert variant="error">{textoError(error)}</Alert>}
      {isLoading && <Esqueleto />}
      {!isLoading && !error && filas.length === 0 && (
        <div className="tarjeta">
          <EstadoVacio icono={MessageSquareWarning} titulo={`No hay reportes${estado === 'Pendiente' ? ' pendientes' : ''}.`}>
            {estado === 'Pendiente' ? 'Todo al día: cuando un conductor escriba desde la app, aparecerá aquí.' : undefined}
          </EstadoVacio>
        </div>
      )}

      <ul className="space-y-3">
        {filas.map(({ item: r, saliendo }) => (
          <TarjetaReporte key={r.id} reporte={r} saliendo={saliendo} puedeResponder={puedeResponder} />
        ))}
      </ul>
    </div>
  );
}

function TarjetaReporte({ reporte, puedeResponder, saliendo }: { reporte: ReporteConductor; puedeResponder: boolean; saliendo: boolean }) {
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const [respuesta, setRespuesta] = useState('');
  const [errorAccion, setErrorAccion] = useState<string | null>(null);

  const responder = useMutation({
    mutationFn: () => responderReporte(reporte.id, { respuesta: respuesta.trim(), version: reporte.version }),
    onSuccess: () => {
      setRespuesta('');
      avisar('Respuesta enviada al conductor');
      void queryClient.invalidateQueries({ queryKey: ['reportes-conductores'] });
    },
    onError: (e) => setErrorAccion(textoError(e)),
  });

  return (
    <li inert={saliendo} className={`${saliendo ? 'animate-salir' : 'animate-aparecer'} tarjeta tarjeta-viva p-4 space-y-2`} data-testid={`reporte-${reporte.id}`}>
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <p className="font-semibold text-slate-900">
          {reporte.conductorCodigo} · {reporte.conductorNombre} — {NOMBRE_TIPO[reporte.tipo]}
        </p>
        <span className="text-xs text-texto-suave">{new Date(reporte.creadoEn).toLocaleString('es-CO', { dateStyle: 'short', timeStyle: 'short' })}</span>
      </div>
      <p className="text-sm text-slate-700">
        {reporte.valor !== null && <span className="font-mono">{formatCOP(reporte.valor)} </span>}
        {reporte.fecha && <span>· {reporte.fecha} </span>}
        {reporte.viajeId !== null && <span>· viaje #{reporte.viajeId}</span>}
      </p>
      {reporte.nota && <p className="text-sm italic text-slate-600">“{reporte.nota}”</p>}

      {reporte.estado === 'Atendido' ? (
        <p className="text-sm text-emerald-800">
          Respondido por {reporte.atendidoPor ?? '—'}: {reporte.respuesta}
        </p>
      ) : (
        puedeResponder && (
          <div className="space-y-2">
            {errorAccion && (
              <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
                {errorAccion}
              </Alert>
            )}
            <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
              Respuesta para el conductor
              <textarea
                value={respuesta}
                onChange={(e) => setRespuesta(e.target.value)}
                maxLength={500}
                rows={2}
                className="mt-1.5 campo px-3 py-2 text-sm normal-case font-normal"
              />
            </label>
            <div className="flex justify-end">
              <Button size="sm" disabled={!respuesta.trim()} isLoading={responder.isPending} onClick={() => responder.mutate()}>
                Responder y marcar atendido
              </Button>
            </div>
          </div>
        )
      )}
    </li>
  );
}
