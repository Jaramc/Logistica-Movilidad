import { useEffect } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { alCambiarCola, enviarPendientes, listarPendientes } from './colaSinSenal';

const CADA_MINUTO = 60_000;
export const CLAVE_COLA = ['cola-conductor'] as const;

/** Lista de pendientes al día, con reintento solo al volver la señal, al abrir la app y cada minuto. */
export function useCola(alEnviar?: (enviados: number) => void) {
  const cliente = useQueryClient();
  // networkMode 'always': la cola es local (IndexedDB). Sin señal react-query pausaría la consulta, y justo sin
  // señal es cuando hay que mostrar "3 gastos pendientes".
  const pendientes = useQuery({ queryKey: CLAVE_COLA, queryFn: listarPendientes, staleTime: Infinity, retry: false, networkMode: 'always' });
  const envio = useMutation({
    networkMode: 'always',
    mutationFn: enviarPendientes,
    onSuccess: (enviados) => {
      if (enviados > 0) alEnviar?.(enviados);
    },
    onSettled: () => cliente.invalidateQueries({ queryKey: CLAVE_COLA }),
  });
  const { mutate } = envio;

  useEffect(() => {
    const quitar = alCambiarCola(() => void cliente.invalidateQueries({ queryKey: CLAVE_COLA }));
    const alVolver = () => mutate();
    window.addEventListener('online', alVolver);
    const reloj = window.setInterval(() => {
      if (navigator.onLine) mutate();
    }, CADA_MINUTO);
    if (navigator.onLine) mutate();
    return () => {
      quitar();
      window.removeEventListener('online', alVolver);
      window.clearInterval(reloj);
    };
  }, [cliente, mutate]);

  return { pendientes: pendientes.data ?? [], enviando: envio.isPending, reintentar: () => mutate() };
}
