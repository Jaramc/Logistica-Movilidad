import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ACCIONES, obtenerAuditoria, type FiltroEntidad } from './auditoriaApi';
import { ApiError } from '../../api/types';
import { ScrollText } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { Avatar } from '../../components/ui/Avatar';
import { Button } from '../../components/ui/Button';
import { FilaEsqueleto, FilaVacia, Pastilla } from '../../components/ui/Estados';

/** Consulta de solo lectura: no hay forma de editar ni borrar registros. */
export function AuditoriaPage({ filtro = null, onQuitarFiltro }: { filtro?: FiltroEntidad | null; onQuitarFiltro?: () => void }) {
  const [pagina, setPagina] = useState(1);
  const [accion, setAccion] = useState('');
  const { data, isLoading, error, isFetching } = useQuery({
    queryKey: ['auditoria', pagina, accion, filtro],
    queryFn: () => obtenerAuditoria(pagina, accion, filtro),
  });

  return (
    <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 className="text-2xl font-bold text-slate-900">Auditoría</h2>
          <p className="text-sm text-texto-suave">Registro de solo lectura de accesos y operaciones sensibles.</p>
        </div>
        <label className="flex flex-col text-xs font-medium text-slate-600">
          Acción
          <select
            value={accion}
            onChange={(e) => {
              setAccion(e.target.value);
              setPagina(1);
            }}
            className="mt-1 campo px-2 py-1 text-sm"
          >
            <option value="">Todas</option>
            {ACCIONES.map((a) => (
              <option key={a} value={a}>
                {a}
              </option>
            ))}
          </select>
        </label>
      </div>

      {filtro && (
        <div className="flex flex-wrap items-center gap-3 animate-aparecer rounded-tarjeta border border-blue-200 bg-blue-50 px-4 py-2 text-sm text-blue-900">
          <span>
            Solo el elemento <strong>{filtro.entidad} #{filtro.entidadId}</strong>.
          </span>
          <Button
            size="sm"
            variant="outline"
            onClick={() => {
              setPagina(1);
              onQuitarFiltro?.();
            }}
          >
            Ver toda la auditoría
          </Button>
        </div>
      )}

      {error && <Alert variant="error">{error instanceof ApiError ? error.getMensajeUsuario() : 'No se pudo consultar la auditoría.'}</Alert>}

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-xs">
          <thead className="bg-slate-50 text-left uppercase text-texto-suave">
            <tr>
              <th className="px-3 py-2">Fecha</th>
              <th className="px-3 py-2">Usuario</th>
              <th className="px-3 py-2">Acción</th>
              <th className="px-3 py-2">Entidad</th>
              <th className="px-3 py-2">IP</th>
              <th className="px-3 py-2">Resultado</th>
              <th className="px-3 py-2">Detalle</th>
            </tr>
          </thead>
          <tbody className="filas">
            {isLoading && <FilaEsqueleto columnas={7} filas={8} />}
            {data?.items.length === 0 && (
              <FilaVacia columnas={7} icono={ScrollText} titulo="No hay registros con este filtro">
                Pruebe con otra acción o vuelva a la auditoría completa.
              </FilaVacia>
            )}
            {data?.items.map((r) => (
              <tr key={r.id}>
                <td className="px-3 py-2 whitespace-nowrap">{new Date(r.fechaUtc).toLocaleString('es-CO')}</td>
                <td className="px-3 py-2">
                  {r.usuarioId ? (
                    <span className="flex items-center gap-2" title={r.usuarioNombre ?? undefined}>
                      <Avatar usuarioId={r.usuarioId} nombre={r.usuarioNombre ?? r.usuarioEmail ?? '?'} foto={r.usuarioFoto} tamano="sm" />
                      {r.usuarioEmail ?? r.usuarioId}
                    </span>
                  ) : (
                    (r.usuarioEmail ?? '—')
                  )}
                </td>
                <td className="px-3 py-2 font-medium">
                  {r.accion}
                  {r.detalle?.includes('"conAyudaDe":"Movi"') && (
                    <span className="ml-2 align-middle">
                      <Pastilla tono="azul">con ayuda de Movi</Pastilla>
                    </span>
                  )}
                </td>
                <td className="px-3 py-2">{r.entidad ? `${r.entidad} ${r.entidadId ?? ''}` : '—'}</td>
                <td className="px-3 py-2">{r.ip ?? '—'}</td>
                <td className="px-3 py-2">
                  <Pastilla tono={r.exito ? 'verde' : 'rojo'}>{r.exito ? 'Éxito' : 'Fallo'}</Pastilla>
                </td>
                {/* Texto plano: React escapa el contenido, nunca se interpreta como HTML. */}
                <td className="px-3 py-2 font-mono text-[11px] text-slate-600 max-w-xs truncate" title={r.detalle ?? ''}>
                  {r.detalle ?? ''}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <div className="flex items-center justify-end gap-2 text-xs text-slate-600">
        <span>
          Página {data?.page ?? pagina} de {Math.max(1, data?.totalPages ?? 1)} · {data?.totalCount ?? 0} registros
        </span>
        <Button size="sm" variant="outline" disabled={pagina <= 1 || isFetching} onClick={() => setPagina((p) => p - 1)}>
          Anterior
        </Button>
        <Button
          size="sm"
          variant="outline"
          disabled={pagina >= (data?.totalPages ?? 1) || isFetching}
          onClick={() => setPagina((p) => p + 1)}
        >
          Siguiente
        </Button>
      </div>
    </div>
  );
}
