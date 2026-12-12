import { useNumeroAnimado } from '../../lib/movimiento';
import { formatCOP } from '../../features/planillas/utils/money';

/** Monto que, al cambiar, sube o baja hasta el valor nuevo. */
export function Contador({ valor, formato = formatCOP }: { valor: number; formato?: (valor: number) => string }) {
  return <>{formato(useNumeroAnimado(valor))}</>;
}
