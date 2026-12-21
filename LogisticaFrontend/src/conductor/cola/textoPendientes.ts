import type { Pendiente } from './colaSinSenal';

/** "3 gastos pendientes por enviar" (los rechazados no cuentan: esos se muestran aparte, con su motivo). */
export function textoPendientes(pendientes: Pendiente[]): string | null {
  const porEnviar = pendientes.filter((p) => !p.rechazo);
  const gastos = porEnviar.filter((p) => p.tipo === 'gasto').length;
  const novedades = porEnviar.length - gastos;
  const partes = [
    gastos > 0 ? `${gastos} ${gastos === 1 ? 'gasto pendiente' : 'gastos pendientes'}` : null,
    novedades > 0 ? `${novedades} ${novedades === 1 ? 'novedad pendiente' : 'novedades pendientes'}` : null,
  ].filter(Boolean);
  return partes.length ? `${partes.join(' y ')} por enviar` : null;
}
