import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { useConSalida } from '../../lib/movimiento';
import { cerrarSesionDe, cerrarSesionesDe, listarSesiones, type Usuario } from './usuariosApi';

const textoError = (e: unknown) => (e instanceof ApiError ? e.getMensajeUsuario() : 'No se pudo completar la operación.');
const NINGUNA: Awaited<ReturnType<typeof listarSesiones>> = [];
const fecha = (valor: string) => new Date(valor).toLocaleString('es-CO');

/** Sesiones abiertas de un usuario. Al cerrarlas dejan de servir en la siguiente petición. */
export function SesionesDeUsuario({ usuario }: { usuario: Usuario }) {
  const queryClient = useQueryClient();
  const clave = ['usuarios', usuario.id, 'sesiones'];
  const { data: sesiones, error } = useQuery({ queryKey: clave, queryFn: () => listarSesiones(usuario.id), staleTime: 0 });
  // También si falla: la sesión pudo cerrarse por otro lado.
  const onSettled = () => queryClient.invalidateQueries({ queryKey: clave });
  const una = useMutation({ mutationFn: (sesionId: string) => cerrarSesionDe(usuario.id, sesionId), onSettled });
  const todas = useMutation({ mutationFn: () => cerrarSesionesDe(usuario.id), onSettled });
  const fallo = error ?? una.error ?? todas.error;
  const filas = useConSalida(sesiones ?? NINGUNA, (s) => s.id);
  const ocupado = una.isPending || todas.isPending;

  return (
    <section aria-label={`Sesiones de ${usuario.email}`} className="space-y-2">
      {fallo && <Alert variant="error">{textoError(fallo)}</Alert>}
      {!sesiones && !error && <p className="text-xs text-texto-suave">Cargando…</p>}
      {sesiones?.length === 0 && <p className="text-xs text-slate-600">No tiene sesiones abiertas.</p>}
      {sesiones && sesiones.length > 0 && (
        <>
          <ul className="divide-y divide-slate-200">
            {filas.map(({ item: s, saliendo }) => (
              <li key={s.id} inert={saliendo} className={`${saliendo ? 'animate-salir' : 'animate-fila'} flex flex-wrap items-center justify-between gap-2 py-2 text-xs text-slate-700`}>
                <span>
                  <strong>{s.agente ?? 'Otro navegador'}</strong>
                  {s.esActual && ' (esta sesión)'} · Red {s.ip ?? 'desconocida'} · Inicio {fecha(s.creadaEn)} · Último uso {fecha(s.ultimoUsoEn)}
                </span>
                <Button size="sm" variant="outline" disabled={ocupado || s.esActual} title={s.esActual ? 'Use «Cerrar sesión» para salir' : undefined} onClick={() => una.mutate(s.id)}>
                  Cerrar esta sesión
                </Button>
              </li>
            ))}
          </ul>
          <Button
            size="sm"
            variant="danger"
            disabled={ocupado || sesiones.every((s) => s.esActual)}
            onClick={() => {
              if (window.confirm(`¿Cerrar las sesiones abiertas de ${usuario.email}? Deberá iniciar sesión de nuevo.`)) todas.mutate();
            }}
          >
            {sesiones.some((s) => s.esActual) ? 'Cerrar las demás' : 'Cerrar todas'}
          </Button>
        </>
      )}
    </section>
  );
}
