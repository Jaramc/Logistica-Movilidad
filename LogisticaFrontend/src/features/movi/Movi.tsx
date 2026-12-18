import { useCallback, useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Send, X } from 'lucide-react';
import { ApiError } from '../../api/types';
import { Button } from '../../components/ui/Button';
import { MoviFigura } from './MoviFigura';
import {
  MAXIMO_CARACTERES,
  confirmarTarjeta,
  conversar,
  estadoMovi,
  type MensajeMovi,
  type TarjetaMovi,
} from './moviApi';
import './movi.css';

/** Duración de la transformación (debe coincidir con movi.css). */
export const DURACION_TRANSFORMACION_MS = 1200;

type Fase = 'camion' | 'transformando' | 'robot' | 'volviendo';
type EstadoTarjeta = 'pendiente' | 'enviando' | 'hecha' | 'descartada';

interface Entrada {
  mensaje: MensajeMovi;
  tarjetas?: TarjetaMovi[];
  error?: boolean;
}

const prefiereMenosMovimiento = () =>
  typeof window !== 'undefined' && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches === true;

const mensajeDeError = (error: unknown, porDefecto: string) =>
  error instanceof ApiError ? error.getMensajeUsuario() : porDefecto;

/**
 * Movi, el asistente del panel. Un camión en la esquina que se arma como robot y abre el chat. Movi
 * consulta con los permisos de la persona y, para las acciones, solo muestra tarjetas: nada se hace
 * hasta pulsar Confirmar, y entonces va por el mismo endpoint que la pantalla normal.
 */
export function Movi() {
  const [fase, setFase] = useState<Fase>('camion');
  const [entradas, setEntradas] = useState<Entrada[]>([]);
  const [texto, setTexto] = useState('');
  const [esperando, setEsperando] = useState(false);
  const [estadosTarjeta, setEstadosTarjeta] = useState<Record<string, EstadoTarjeta>>({});
  const temporizador = useRef<number | undefined>(undefined);
  const campo = useRef<HTMLTextAreaElement>(null);
  const boton = useRef<HTMLButtonElement>(null);
  const finDeLista = useRef<HTMLDivElement>(null);
  const queryClient = useQueryClient();

  const abierto = fase === 'robot';
  const { data: estado } = useQuery({ queryKey: ['movi', 'estado'], queryFn: estadoMovi, staleTime: 5 * 60_000, retry: false });
  const disponible = estado?.disponible === true;

  const cambiar = useCallback((intermedia: Fase, final: Fase) => {
    window.clearTimeout(temporizador.current);
    if (prefiereMenosMovimiento()) {
      setFase(final);
      return;
    }
    setFase(intermedia);
    temporizador.current = window.setTimeout(() => setFase(final), DURACION_TRANSFORMACION_MS);
  }, []);

  const abrir = () => cambiar('transformando', 'robot');
  const cerrar = useCallback(() => {
    cambiar('volviendo', 'camion');
    boton.current?.focus();
  }, [cambiar]);

  useEffect(() => () => window.clearTimeout(temporizador.current), []);

  useEffect(() => {
    if (!abierto) return;
    campo.current?.focus();
    const alPresionar = (e: KeyboardEvent) => {
      if (e.key === 'Escape') cerrar();
    };
    window.addEventListener('keydown', alPresionar);
    return () => window.removeEventListener('keydown', alPresionar);
  }, [abierto, cerrar]);

  useEffect(() => {
    finDeLista.current?.scrollIntoView?.({ block: 'end' });
  }, [entradas, esperando]);

  const enviar = async () => {
    const limpio = texto.trim();
    if (!limpio || esperando || !disponible) return;
    const historial = [...entradas.filter((e) => !e.error).map((e) => e.mensaje), { rol: 'usuario' as const, texto: limpio }];
    setEntradas((previas) => [...previas, { mensaje: { rol: 'usuario', texto: limpio } }]);
    setTexto('');
    setEsperando(true);
    try {
      const respuesta = await conversar(historial);
      setEntradas((previas) => [...previas, { mensaje: { rol: 'movi', texto: respuesta.texto }, tarjetas: respuesta.tarjetas }]);
    } catch (error) {
      setEntradas((previas) => [
        ...previas,
        { mensaje: { rol: 'movi', texto: mensajeDeError(error, 'Movi no pudo responder. Intente de nuevo.') }, error: true },
      ]);
    } finally {
      setEsperando(false);
      campo.current?.focus();
    }
  };

  const confirmar = async (tarjeta: TarjetaMovi) => {
    setEstadosTarjeta((e) => ({ ...e, [tarjeta.id]: 'enviando' }));
    try {
      const resultado = await confirmarTarjeta(tarjeta);
      setEstadosTarjeta((e) => ({ ...e, [tarjeta.id]: 'hecha' }));
      const numero = resultado && typeof resultado === 'object' && typeof resultado.id === 'number' && tarjeta.titulo === 'Crear viaje'
        ? ` Viaje #${resultado.id} creado.`
        : '';
      setEntradas((previas) => [...previas, { mensaje: { rol: 'movi', texto: `Listo: «${tarjeta.titulo}» quedó registrado.${numero}` } }]);
      void queryClient.invalidateQueries();
    } catch (error) {
      setEstadosTarjeta((e) => ({ ...e, [tarjeta.id]: 'pendiente' }));
      setEntradas((previas) => [
        ...previas,
        { mensaje: { rol: 'movi', texto: mensajeDeError(error, 'No se pudo completar la acción.') }, error: true },
      ]);
    }
  };

  const descartar = (tarjeta: TarjetaMovi) => setEstadosTarjeta((e) => ({ ...e, [tarjeta.id]: 'descartada' }));

  const forma = fase === 'robot' || fase === 'transformando' ? 'robot' : 'camion';

  return (
    <>
      {abierto && (
        <section
          role="dialog"
          aria-modal="false"
          aria-labelledby="movi-titulo"
          className="fixed bottom-24 right-4 z-40 flex h-[min(32rem,calc(100vh-8rem))] w-[min(24rem,calc(100vw-2rem))] flex-col overflow-hidden rounded-xl border border-borde bg-superficie shadow-2xl animate-aparecer"
        >
          <header className="flex items-center justify-between border-b border-borde bg-marca px-4 py-3 text-white">
            <div>
              <h2 id="movi-titulo" className="text-base font-semibold">Movi</h2>
              <p className="text-xs text-blue-100">Asistente del panel</p>
            </div>
            <button type="button" onClick={cerrar} aria-label="Cerrar el chat de Movi" className="rounded p-1 hover:bg-white/15">
              <X className="h-5 w-5" aria-hidden="true" />
            </button>
          </header>

          <div className="flex-1 space-y-3 overflow-y-auto p-4 text-sm" aria-live="polite">
            {!estado ? (
              <p className="text-texto-suave">Cargando…</p>
            ) : !disponible ? (
              <p className="text-texto-suave">
                Movi no está disponible en este momento. El resto del panel funciona normalmente.
              </p>
            ) : entradas.length === 0 ? (
              <p className="text-texto-suave">
                Hola, soy Movi. Puedo consultar viajes, conductores y soportes, buscar a quién pertenece un NIT y preparar
                acciones para que usted las confirme. Por ejemplo: «¿Cómo va el viaje de la placa ABC123?».
              </p>
            ) : null}

            {entradas.map((entrada, i) => (
              <div key={i} className={entrada.mensaje.rol === 'usuario' ? 'flex justify-end' : 'flex justify-start'}>
                <div className="max-w-[85%] space-y-2">
                  <p
                    className={
                      entrada.mensaje.rol === 'usuario'
                        ? 'whitespace-pre-wrap rounded-lg bg-marca px-3 py-2 text-white'
                        : entrada.error
                          ? 'whitespace-pre-wrap rounded-lg bg-rose-50 px-3 py-2 text-peligro'
                          : 'whitespace-pre-wrap rounded-lg bg-slate-100 px-3 py-2 text-texto'
                    }
                  >
                    <span className="sr-only">{entrada.mensaje.rol === 'usuario' ? 'Usted: ' : 'Movi: '}</span>
                    {entrada.mensaje.texto}
                  </p>
                  {entrada.tarjetas?.map((tarjeta) => {
                    const estadoTarjeta = estadosTarjeta[tarjeta.id] ?? 'pendiente';
                    return (
                      <article key={tarjeta.id} aria-label={`Propuesta: ${tarjeta.titulo}`} className="rounded-lg border border-marca/40 bg-marca-suave p-3">
                        <h3 className="font-semibold text-texto">{tarjeta.titulo}</h3>
                        <ul className="mt-1 space-y-0.5 text-texto-suave">
                          {tarjeta.detalle.map((d) => (
                            <li key={d}>{d}</li>
                          ))}
                        </ul>
                        {estadoTarjeta === 'hecha' ? (
                          <p className="mt-2 font-medium text-exito">Confirmado.</p>
                        ) : estadoTarjeta === 'descartada' ? (
                          <p className="mt-2 text-texto-suave">Descartado.</p>
                        ) : (
                          <div className="mt-3 flex gap-2">
                            <Button size="sm" onClick={() => void confirmar(tarjeta)} isLoading={estadoTarjeta === 'enviando'} loadingText="Confirmando…">
                              Confirmar
                            </Button>
                            <Button size="sm" variant="ghost" onClick={() => descartar(tarjeta)} disabled={estadoTarjeta === 'enviando'}>
                              Descartar
                            </Button>
                          </div>
                        )}
                      </article>
                    );
                  })}
                </div>
              </div>
            ))}
            {esperando && <p className="text-texto-suave">Movi está pensando…</p>}
            <div ref={finDeLista} />
          </div>

          {disponible && (
            <form
              className="border-t border-borde p-3"
              onSubmit={(e) => {
                e.preventDefault();
                void enviar();
              }}
            >
              <div className="flex items-end gap-2">
                <label htmlFor="movi-mensaje" className="sr-only">Mensaje para Movi</label>
                <textarea
                  id="movi-mensaje"
                  ref={campo}
                  rows={2}
                  maxLength={MAXIMO_CARACTERES}
                  value={texto}
                  onChange={(e) => setTexto(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' && !e.shiftKey) {
                      e.preventDefault();
                      void enviar();
                    }
                  }}
                  placeholder="Escriba su pregunta…"
                  className="campo min-h-[2.75rem] flex-1 resize-none px-3 py-2 text-sm"
                />
                <Button type="submit" aria-label="Enviar mensaje" disabled={esperando || texto.trim() === ''}>
                  <Send className="h-4 w-4" aria-hidden="true" />
                </Button>
              </div>
              <p className="mt-1 text-right text-xs text-texto-suave">{texto.length}/{MAXIMO_CARACTERES}</p>
            </form>
          )}
        </section>
      )}

      <button
        ref={boton}
        type="button"
        onClick={() => (abierto || fase === 'transformando' ? cerrar() : abrir())}
        aria-expanded={abierto}
        aria-label={abierto ? 'Cerrar Movi' : 'Abrir Movi, el asistente'}
        data-fase={fase}
        className="movi-boton fixed bottom-4 right-4 z-40 h-16 w-16 rounded-full border border-borde bg-superficie p-2 shadow-lg"
      >
        <MoviFigura forma={forma} />
      </button>
    </>
  );
}
