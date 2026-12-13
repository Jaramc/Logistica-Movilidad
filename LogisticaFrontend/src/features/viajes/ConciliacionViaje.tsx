import { useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { useClaveIdempotencia } from '../../api/idempotencia';
import { Scale } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { Contador } from '../../components/ui/Contador';
import { Esqueleto, FilaVacia } from '../../components/ui/Estados';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { Presencia } from '../../components/ui/Presencia';
import { describirSaldo, formatCOP } from '../planillas/utils/money';
import { anularJustificacion, justificarSinSoporte, obtenerConciliacion, type CategoriaConciliacion } from './conciliacionApi';

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

interface Props {
  viajeId: number;
  /** Revisor o Administrador, con el viaje sin aprobar y en modo Soportes. */
  puedeJustificar: boolean;
  onCambio: () => void;
}

/** Pestaña Conciliación (fase 3): declarado contra soportado por categoría, totales y justificaciones sin soporte. */
export function ConciliacionViaje({ viajeId, puedeJustificar, onCambio }: Props) {
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const clave = ['viajes', 'conciliacion', viajeId];
  const { data, isLoading, error } = useQuery({ queryKey: clave, queryFn: () => obtenerConciliacion(viajeId) });
  const [justificando, setJustificando] = useState<CategoriaConciliacion | null>(null);
  const [errorAccion, setErrorAccion] = useState<string | null>(null);

  const refrescar = () => {
    void queryClient.invalidateQueries({ queryKey: clave });
    void queryClient.invalidateQueries({ queryKey: ['viajes', 'alertas', viajeId] });
    onCambio();
  };

  const anular = useMutation({
    mutationFn: ({ id, motivo }: { id: number; motivo: string }) => anularJustificacion(viajeId, id, motivo),
    onSuccess: refrescar,
    onError: (e) => setErrorAccion(textoError(e)),
  });

  if (isLoading) return <Esqueleto texto="Cargando conciliación…" lineas={6} />;
  if (error || !data) return <Alert variant="error">{textoError(error)}</Alert>;

  const enSoportes = data.modoLiquidacion === 'Soportes';
  const diferenciaSaldo = data.saldoNuevoDeclarado !== null ? data.saldoNuevoDeclarado : null;

  return (
    <div className="space-y-4">
      {!enSoportes && (
        <Alert variant="info">Este viaje se liquida con la planilla: la tabla es solo informativa y no lleva justificaciones.</Alert>
      )}
      {errorAccion && (
        <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
          {errorAccion}
        </Alert>
      )}

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-sm">
          <caption className="sr-only">Conciliación por categoría</caption>
          <thead className="bg-slate-50 text-left text-xs uppercase text-texto-suave">
            <tr>
              <th className="px-3 py-2">Categoría</th>
              <th className="px-3 py-2 text-right">Declarado</th>
              <th className="px-3 py-2 text-right">Soportado</th>
              <th className="px-3 py-2 text-right">Justificado</th>
              <th className="px-3 py-2 text-right">Diferencia</th>
              <th className="px-3 py-2" />
            </tr>
          </thead>
          <tbody className="filas">
            {data.categorias.length === 0 && (
              <FilaVacia columnas={6} icono={Scale} titulo="Sin gastos declarados ni soportes aceptados.">
                La comparación aparece cuando llegue la planilla o se acepte el primer soporte.
              </FilaVacia>
            )}
            {data.categorias.map((c) => (
              <tr key={c.categoria} aria-label={`Categoría ${c.categoria}`}>
                <td className="px-3 py-2 font-medium">{c.categoria}</td>
                <td className="px-3 py-2 text-right font-mono">{formatCOP(c.declarado)}</td>
                <td className="px-3 py-2 text-right font-mono">
                  {formatCOP(c.soportado + c.porRegla)}
                  {c.porRegla > 0 && <span className="block text-[11px] text-texto-suave">por regla {formatCOP(c.porRegla)}</span>}
                </td>
                <td className="px-3 py-2 text-right font-mono">{formatCOP(c.justificado)}</td>
                <td className={`px-3 py-2 text-right font-mono ${c.porJustificar > 0 ? 'text-rose-700 font-semibold' : ''}`}>
                  {formatCOP(c.diferencia - c.justificado)}
                </td>
                <td className="px-3 py-2 text-right">
                  {puedeJustificar && enSoportes && c.porJustificar > 0 && (
                    <Button size="sm" variant="outline" onClick={() => setJustificando(c)}>
                      Justificar sin soporte
                    </Button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <Presencia abierto={justificando !== null}>
        {justificando && <FormularioJustificacion
          key={justificando.categoria}
          viajeId={viajeId}
          categoria={justificando}
          onCerrar={() => setJustificando(null)}
          onCreada={() => {
            setJustificando(null);
            avisar('Justificación guardada');
            refrescar();
          }}
        />}
      </Presencia>

      <div className="tarjeta p-5 grid gap-3 sm:grid-cols-3 text-sm">
        <Dato etiqueta="Soportes aceptados" valor={<Contador valor={data.totalSoportado} />} />
        <Dato etiqueta="Porcentaje por regla" valor={formatCOP(data.porcentaje)} />
        <Dato etiqueta="Justificado sin soporte" valor={<Contador valor={data.totalJustificado} />} />
        <Dato etiqueta="Calculado" valor={<Contador valor={data.calculado} />} />
        <Dato etiqueta="Declarado en la planilla" valor={data.totalGastosEscrito !== null ? formatCOP(data.totalGastosEscrito) : '—'} />
        <Dato etiqueta="Traslados" valor={formatCOP(data.totalTraslados)} />
        <Dato etiqueta="Saldo del viaje calculado" valor={<Contador valor={data.saldoViajeCalculado} formato={describirSaldo} />} destacado />
        <Dato etiqueta="Saldo nuevo declarado" valor={diferenciaSaldo !== null ? describirSaldo(diferenciaSaldo) : '—'} />
      </div>

      {data.justificaciones.length > 0 && (
        <div className="tarjeta p-5 space-y-2">
          <h4 className="font-semibold text-slate-800 text-sm">Justificaciones sin soporte</h4>
          <ul className="divide-y divide-slate-100 text-sm">
            {data.justificaciones.map((j) => (
              <li key={j.id} className="py-2 flex flex-wrap items-center justify-between gap-2">
                <span className={`transition-colors ${j.vigente ? '' : 'line-through text-texto-suave'}`}>
                  <strong>{j.categoria}</strong> · {formatCOP(j.valor)} · {j.texto}
                  {!j.vigente && <span className="no-underline ml-2 text-xs">(anulada: {j.motivoAnulacion})</span>}
                </span>
                {puedeJustificar && enSoportes && j.vigente && (
                  <Button
                    size="sm"
                    variant="ghost"
                    isLoading={anular.isPending}
                    onClick={() => {
                      const motivo = window.prompt('Motivo de la anulación:');
                      if (motivo && motivo.trim()) anular.mutate({ id: j.id, motivo: motivo.trim() });
                    }}
                  >
                    Anular
                  </Button>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}

function Dato({ etiqueta, valor, destacado = false }: { etiqueta: string; valor: ReactNode; destacado?: boolean }) {
  return (
    <div>
      <p className="text-xs uppercase text-texto-suave">{etiqueta}</p>
      <p className={`font-mono ${destacado ? 'font-bold text-slate-900' : 'font-semibold'}`}>{valor}</p>
    </div>
  );
}

function FormularioJustificacion({
  viajeId,
  categoria,
  onCerrar,
  onCreada,
}: {
  viajeId: number;
  categoria: CategoriaConciliacion;
  onCerrar: () => void;
  onCreada: () => void;
}) {
  const [valor, setValor] = useState(categoria.porJustificar);
  const [texto, setTexto] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [clave, renovarClave] = useClaveIdempotencia();
  const mutacion = useMutation({
    mutationFn: () => justificarSinSoporte(viajeId, { categoria: categoria.categoria, valor, texto: texto.trim() }, clave),
    onSuccess: () => {
      renovarClave();
      onCreada();
    },
    onError: (e) => setError(textoError(e)),
  });
  const excede = valor > categoria.porJustificar;

  return (
    <div className="bg-slate-50 border border-slate-200 rounded-xl p-4 space-y-3" role="region" aria-label={`Justificar ${categoria.categoria}`}>
      <div className="flex items-center justify-between">
        <h4 className="font-semibold text-slate-800 text-sm">
          Justificar sin soporte · {categoria.categoria} (hasta {formatCOP(categoria.porJustificar)})
        </h4>
        <button type="button" onClick={onCerrar} className="boton-texto">
          Cerrar
        </button>
      </div>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-3">
        <MoneyInput label="Valor" value={valor} onChange={setValor} />
        <div className="sm:col-span-2">
          <Input label="Justificación" value={texto} onChange={(e) => setTexto(e.target.value)} maxLength={500} />
        </div>
      </div>
      {excede && <p className="text-xs text-rose-700">El valor no puede pasar de {formatCOP(categoria.porJustificar)}.</p>}
      <div className="flex justify-end">
        <Button size="sm" isLoading={mutacion.isPending} disabled={valor <= 0 || excede || !texto.trim()} onClick={() => mutacion.mutate()}>
          Guardar justificación
        </Button>
      </div>
    </div>
  );
}
