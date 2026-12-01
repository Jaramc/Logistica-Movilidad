import { useQuery } from '@tanstack/react-query';
import { obtenerEstadoSincronizacion } from '../features/reportes/reportesApi';

function haceCuanto(iso: string, ahora: number): string {
  const minutos = Math.max(0, Math.round((ahora - new Date(iso).getTime()) / 60000));
  if (minutos < 1) return 'hace menos de un minuto';
  if (minutos < 60) return `hace ${minutos} min`;
  const horas = Math.round(minutos / 60);
  return horas < 24 ? `hace ${horas} h` : `hace ${Math.round(horas / 24)} d`;
}

/**
 * Estado de la sincronización con SharePoint en el encabezado. Solo se monta para el
 * Administrador (el endpoint también lo exige). Se refresca cada minuto.
 */
export function IndicadorSincronizacion() {
  const { data, error, dataUpdatedAt } = useQuery({
    queryKey: ['sharepoint', 'estado'],
    queryFn: obtenerEstadoSincronizacion,
    refetchInterval: 60_000,
  });

  if (error) {
    return (
      <span className="flex items-center gap-1.5 text-xs text-slate-300" data-testid="indicador-sincronizacion">
        <span className="h-2 w-2 rounded-full bg-slate-500" aria-hidden /> Sincronización: sin datos
      </span>
    );
  }
  if (!data) return null;

  let color = 'bg-emerald-400';
  let texto: string;
  let detalle: string | undefined;
  if (data.modo === 'Deshabilitado') {
    color = 'bg-slate-400';
    texto = data.mensaje ?? 'Sincronización con SharePoint deshabilitada';
  } else if (data.ultimoError) {
    color = 'bg-amber-400';
    texto = 'Sincronización con errores';
    detalle = data.ultimoError;
  } else if (data.ultimaEjecucion) {
    texto = `Sincronizado ${haceCuanto(data.ultimaEjecucion, dataUpdatedAt)}`;
  } else {
    color = 'bg-slate-400';
    texto = 'Sincronización sin ejecutar';
  }
  if (data.modo === 'Falso') texto += ' (simulado)';

  return (
    <span
      className="flex items-center gap-1.5 text-xs text-slate-300 max-w-xs truncate"
      title={detalle ? `Último error: ${detalle}` : texto}
      data-testid="indicador-sincronizacion"
    >
      <span className={`h-2 w-2 shrink-0 rounded-full ${color}`} aria-hidden />
      {texto}
      {data.publicacionesPendientes > 0 && <span className="text-slate-400">· {data.publicacionesPendientes} por publicar</span>}
    </span>
  );
}
