import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { ShieldCheck } from 'lucide-react';
import { useConSalida } from '../../lib/movimiento';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { FilaEsqueleto, FilaVacia } from '../../components/ui/Estados';
import { Input } from '../../components/ui/Input';
import { Presencia } from '../../components/ui/Presencia';
import type { FiltroEntidad } from '../auditoria/auditoriaApi';
import { liberarElemento, listarDetenidos, type ElementoDetenido } from './detenidosApi';

const CLAVE = ['elementos-detenidos'];
const NINGUNO: ElementoDetenido[] = [];
const claveDe = (d: ElementoDetenido) => `${d.lista}-${d.itemId}`;

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

const fechaHora = (valor: string | null) =>
  valor ? new Date(valor).toLocaleString('es-CO', { dateStyle: 'short', timeStyle: 'short' }) : 'sin fecha';

/** Solo Administrador: elementos de SharePoint detenidos por una edición que no hizo su dueño o por un error al guardarlos (H24). */
export function ElementosDetenidosPage({ onVerAuditoria }: { onVerAuditoria: (filtro: FiltroEntidad) => void }) {
  const queryClient = useQueryClient();
  const [liberando, setLiberando] = useState<ElementoDetenido | null>(null);
  const [liberado, setLiberado] = useState<string | null>(null);
  const { data: detenidos = NINGUNO, isLoading, error } = useQuery({ queryKey: CLAVE, queryFn: listarDetenidos });
  const filas = useConSalida(detenidos, claveDe);

  return (
    <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-6">
      <div>
        <h2 className="text-2xl font-bold text-slate-900">Elementos detenidos</h2>
        <p className="text-sm text-texto-suave">
          Elementos de SharePoint que alguien distinto del dueño editó, o que no se pudieron guardar. Los editados no se
          procesan hasta que los liberes; los que fallaron entran solos si el dueño los corrige, o puedes liberarlos para
          reintentarlos.
        </p>
      </div>

      {error && <Alert variant="error">{textoError(error)}</Alert>}
      {liberado && (
        <Alert variant="success" onDismiss={() => setLiberado(null)}>
          {liberado} quedó liberado. Se procesa en el siguiente ciclo de sincronización.
        </Alert>
      )}
      <Presencia abierto={liberando !== null}>
        {liberando && <FormularioLiberar
          key={claveDe(liberando)}
          elemento={liberando}
          onCerrar={() => setLiberando(null)}
          onLiberado={() => {
            setLiberado(`${liberando.lista} #${liberando.itemId}`);
            setLiberando(null);
            void queryClient.invalidateQueries({ queryKey: CLAVE });
          }}
          onError={() => void queryClient.invalidateQueries({ queryKey: CLAVE })}
        />}
      </Presencia>

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase text-texto-suave">
            <tr>
              <th className="px-4 py-2">Lista</th>
              <th className="px-4 py-2">Elemento</th>
              <th className="px-4 py-2">Dueño</th>
              <th className="px-4 py-2">Motivo</th>
              <th className="px-4 py-2">Acciones</th>
            </tr>
          </thead>
          <tbody className="filas">
            {isLoading && <FilaEsqueleto columnas={5} filas={3} />}
            {!isLoading && !error && filas.length === 0 && (
              <FilaVacia columnas={5} icono={ShieldCheck} titulo="No hay elementos detenidos.">
                Todo lo que llegó de SharePoint se procesó.
              </FilaVacia>
            )}
            {filas.map(({ item: d, saliendo }) => (
              <tr key={claveDe(d)} inert={saliendo} className={saliendo ? 'animate-salir!' : undefined} data-testid={`detenido-${d.lista}-${d.itemId}`}>
                <td className="px-4 py-2">{d.lista}</td>
                <td className="px-4 py-2 font-mono">#{d.itemId}</td>
                <td className="px-4 py-2">{d.dueno ?? `Cuenta sin vincular (${d.duenoId})`}</td>
                <td className="px-4 py-2">
                  {d.motivo === 'ErrorPermanente' ? (
                    <div className="space-y-1">
                      <p className="font-medium text-red-700">Error al guardar · {fechaHora(d.detenidoEn)}</p>
                      {d.error && <p className="text-xs text-slate-600 break-words max-w-md">{d.error}</p>}
                    </div>
                  ) : (
                    <ul className="space-y-1">
                      <li className="font-medium text-amber-800">Editado por otra persona</li>
                      {d.ediciones.map((e) => (
                        <li key={e.version}>
                          {e.editor ?? `Cuenta sin vincular (${e.editorId})`} · {fechaHora(e.editadoEn)}
                        </li>
                      ))}
                    </ul>
                  )}
                </td>
                <td className="px-4 py-2 space-x-2 whitespace-nowrap">
                  <Button size="sm" variant="outline" onClick={() => onVerAuditoria({ entidad: d.lista, entidadId: String(d.itemId) })}>
                    Ver auditoría
                  </Button>
                  <Button size="sm" onClick={() => setLiberando(d)}>
                    Liberar
                  </Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function FormularioLiberar({ elemento, onCerrar, onLiberado, onError }: {
  elemento: ElementoDetenido;
  onCerrar: () => void;
  onLiberado: () => void;
  onError: () => void;
}) {
  const [comentario, setComentario] = useState('');
  const liberar = useMutation({
    mutationFn: () => liberarElemento(elemento.lista, elemento.itemId, { comentario: comentario.trim(), version: elemento.version }),
    onSuccess: onLiberado,
    onError,
  });

  return (
    <div role="region" aria-label="Liberar elemento" className="bg-amber-50 border border-amber-200 rounded-xl p-5 space-y-3">
      <h3 className="font-bold text-slate-900">
        Liberar {elemento.lista} #{elemento.itemId}
      </h3>
      <p className="text-sm text-amber-900">
        {elemento.motivo === 'ErrorPermanente'
          ? 'Se reintentará tal como está ahora en SharePoint. Si el error viene de los datos, volverá a fallar: pide al conductor que lo corrija (al corregirlo entra solo).'
          : 'Se procesará tal como está ahora en SharePoint, con el cambio ajeno incluido. Si hay que deshacerlo, corrígelo allá antes de liberar.'}
      </p>
      {liberar.isError && <Alert variant="error">{textoError(liberar.error)}</Alert>}
      <Input label="Comentario" value={comentario} onChange={(e) => setComentario(e.target.value)} maxLength={500} required />
      <div className="flex justify-end gap-2">
        <Button variant="outline" size="sm" onClick={onCerrar}>
          Cancelar
        </Button>
        <Button size="sm" isLoading={liberar.isPending} disabled={!comentario.trim()} onClick={() => liberar.mutate()}>
          Confirmar liberación
        </Button>
      </div>
    </div>
  );
}
