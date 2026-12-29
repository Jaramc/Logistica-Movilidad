import { useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../api/types';
import { useClaveIdempotencia } from '../../api/idempotencia';
import { IdCard, ReceiptText } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { useAvisar } from '../../components/ui/avisosContext';
import { Button } from '../../components/ui/Button';
import { FilaEsqueleto, FilaVacia, Pastilla } from '../../components/ui/Estados';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { Presencia } from '../../components/ui/Presencia';
import { describirSaldo } from '../planillas/utils/money';
import { hoyLocalISO } from '../../lib/fechas';
import { useSesion } from '../auth/sesionContext';
import { DialogoCodigoAcceso, EstadoAccesoApp } from './AccesoApp';
import {
  actualizarConductor,
  crearAcceso,
  crearConductor,
  desactivarConductor,
  obtenerMovimientos,
  registrarSaldoInicial,
  listarConductores,
  quitarAcceso,
  vincularCuentaMicrosoft,
  type AccesoCreado,
  type Conductor,
} from './conductoresApi';

const CLAVE = ['conductores'];

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    return campos || error.getMensajeUsuario();
  }
  return 'No se pudo completar la operación.';
}

function TarjetaSaldo({ saldo }: { saldo: number }) {
  const color = saldo > 0 ? 'text-emerald-700' : saldo < 0 ? 'text-rose-700' : 'text-texto-suave';
  return <span className={`font-mono font-semibold ${color}`}>{describirSaldo(saldo)}</span>;
}

export function ConductoresPage() {
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const { usuario } = useSesion();
  const esAdministrador = usuario?.roles.includes('Administrador') ?? false;
  const [cuentaDe, setCuentaDe] = useState<Conductor | null>(null);
  const { data: conductores = [], isLoading, error } = useQuery({ queryKey: CLAVE, queryFn: () => listarConductores() });

  const [nombreCompleto, setNombreCompleto] = useState('');
  const [cedula, setCedula] = useState('');
  const [errorAccion, setErrorAccion] = useState<string | null>(null);
  const [editando, setEditando] = useState<Conductor | null>(null);
  const [nombreEdicion, setNombreEdicion] = useState('');
  const [saldoInicialPara, setSaldoInicialPara] = useState<Conductor | null>(null);
  const [movimientosDe, setMovimientosDe] = useState<Conductor | null>(null);
  const [codigoDe, setCodigoDe] = useState<{ conductor: Conductor; acceso: AccesoCreado } | null>(null);

  const refrescar = () => queryClient.invalidateQueries({ queryKey: CLAVE });
  const alFallar = (e: unknown) => setErrorAccion(textoError(e));

  const crear = useMutation({
    mutationFn: crearConductor,
    onSuccess: () => {
      setNombreCompleto('');
      setCedula('');
      avisar('Conductor creado');
      void refrescar();
    },
    onError: alFallar,
  });

  const actualizar = useMutation({
    mutationFn: (v: { id: number; nombreCompleto: string }) => actualizarConductor(v.id, { nombreCompleto: v.nombreCompleto }),
    onSuccess: () => {
      setEditando(null);
      avisar('Nombre actualizado');
      void refrescar();
    },
    onError: alFallar,
  });

  const desactivar = useMutation({ mutationFn: desactivarConductor, onSuccess: refrescar, onError: alFallar });

  // El código vuelve una sola vez, en la respuesta: se muestra en el diálogo y no se guarda en ningún lado.
  const darAcceso = useMutation({
    mutationFn: (c: Conductor) => crearAcceso(c.id),
    onSuccess: (acceso, c) => {
      setCodigoDe({ conductor: c, acceso });
      void refrescar();
    },
    onError: alFallar,
  });

  const retirarAcceso = useMutation({
    mutationFn: (c: Conductor) => quitarAcceso(c.id),
    onSuccess: (_, c) => {
      avisar(`Se le quitó el acceso a la app a ${c.nombreCompleto}`);
      void refrescar();
    },
    onError: alFallar,
  });

  const columnas = esAdministrador ? 8 : 7;

  const enviarCreacion = (e: FormEvent) => {
    e.preventDefault();
    setErrorAccion(null);
    crear.mutate({ nombreCompleto: nombreCompleto.trim(), cedula: cedula.trim() });
  };

  return (
    <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8 space-y-6">
      <div>
        <h2 className="text-2xl font-bold text-slate-900">Conductores</h2>
        <p className="text-sm text-texto-suave">
          El código y el saldo los administra el sistema. Nunca se borra un conductor: solo se desactiva.
        </p>
      </div>

      {errorAccion && (
        <Alert variant="error" onDismiss={() => setErrorAccion(null)}>
          {errorAccion}
        </Alert>
      )}
      {error && <Alert variant="error">{textoError(error)}</Alert>}

      <form onSubmit={enviarCreacion} className="tarjeta p-4 grid gap-3 sm:grid-cols-4 items-start">
        <Input label="Nombre completo" value={nombreCompleto} onChange={(e) => setNombreCompleto(e.target.value)} maxLength={150} required />
        <Input
          label="Cédula"
          value={cedula}
          onChange={(e) => setCedula(e.target.value.replace(/\D/g, ''))}
          minLength={6}
          maxLength={12}
          required
          helperText="Solo dígitos, entre 6 y 12."
        />
        <Button type="submit" className="sm:mt-5.5" isLoading={crear.isPending} disabled={!nombreCompleto || !cedula}>
          Crear conductor
        </Button>
      </form>

      <div className="tarjeta overflow-x-auto">
        <table className="min-w-full text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase text-texto-suave">
            <tr>
              <th className="px-4 py-2">Código</th>
              <th className="px-4 py-2">Nombre</th>
              <th className="px-4 py-2">Cédula</th>
              <th className="px-4 py-2">Cuenta Microsoft 365</th>
              <th className="px-4 py-2">Estado</th>
              {esAdministrador && <th className="px-4 py-2">Acceso a la app</th>}
              <th className="px-4 py-2">Saldo</th>
              <th className="px-4 py-2">Acciones</th>
            </tr>
          </thead>
          <tbody className="filas">
            {isLoading && <FilaEsqueleto columnas={columnas} />}
            {!isLoading && !error && conductores.length === 0 && (
              <FilaVacia columnas={columnas} icono={IdCard} titulo="Todavía no hay conductores">
                Cree el primero con el formulario de arriba.
              </FilaVacia>
            )}
            {conductores.map((c) => (
              <tr key={c.id}>
                <td className="px-4 py-2 font-mono text-xs">{c.codigo}</td>
                <td className="px-4 py-2">
                  {editando?.id === c.id ? (
                    <input
                      value={nombreEdicion}
                      onChange={(e) => setNombreEdicion(e.target.value)}
                      maxLength={150}
                      className="campo px-2 py-1 text-sm w-full"
                    />
                  ) : (
                    c.nombreCompleto
                  )}
                </td>
                <td className="px-4 py-2 font-mono text-xs">{c.cedula}</td>
                <td className="px-4 py-2 text-xs" data-testid={`cuenta-${c.id}`}>
                  {c.cuentaVinculada ? <span className="font-mono">{c.cuentaMicrosoft}</span> : <span className="text-texto-suave">Sin vincular</span>}
                </td>
                <td className="px-4 py-2">
                  <Pastilla tono={c.activo ? 'verde' : 'neutro'}>{c.activo ? 'Activo' : 'Inactivo'}</Pastilla>
                </td>
                {esAdministrador && (
                  <td className="px-4 py-2" data-testid={`acceso-${c.id}`}>
                    <EstadoAccesoApp acceso={c.accesoApp} />
                  </td>
                )}
                <td className="px-4 py-2">
                  <TarjetaSaldo saldo={c.saldo} />
                </td>
                <td className="px-4 py-2 space-x-2 whitespace-nowrap">
                  {editando?.id === c.id ? (
                    <>
                      <Button
                        size="sm"
                        isLoading={actualizar.isPending}
                        onClick={() => actualizar.mutate({ id: c.id, nombreCompleto: nombreEdicion.trim() })}
                      >
                        Guardar
                      </Button>
                      <Button size="sm" variant="outline" onClick={() => setEditando(null)}>
                        Cancelar
                      </Button>
                    </>
                  ) : (
                    <>
                      <Button
                        size="sm"
                        variant="outline"
                        onClick={() => {
                          setEditando(c);
                          setNombreEdicion(c.nombreCompleto);
                        }}
                      >
                        Editar
                      </Button>
                      {!c.tieneMovimientos && (
                        <Button size="sm" variant="secondary" onClick={() => setSaldoInicialPara(c)}>
                          Saldo inicial
                        </Button>
                      )}
                      <Button size="sm" variant="outline" onClick={() => setMovimientosDe(c)}>
                        Movimientos
                      </Button>
                      {esAdministrador && (
                        <Button size="sm" variant="outline" onClick={() => setCuentaDe(c)}>
                          Cuenta 365
                        </Button>
                      )}
                      {esAdministrador && c.activo && (
                        <BotonesAcceso
                          conductor={c}
                          ocupado={darAcceso.isPending || retirarAcceso.isPending}
                          onDar={() => {
                            setErrorAccion(null);
                            darAcceso.mutate(c);
                          }}
                          onQuitar={() => {
                            setErrorAccion(null);
                            retirarAcceso.mutate(c);
                          }}
                        />
                      )}
                      <Button
                        size="sm"
                        variant={c.activo ? 'danger' : 'success'}
                        onClick={() => {
                          if (window.confirm(`¿${c.activo ? 'Desactivar' : 'Activar'} a ${c.nombreCompleto}?`)) {
                            desactivar.mutate(c.id);
                          }
                        }}
                      >
                        {c.activo ? 'Desactivar' : 'Activar'}
                      </Button>
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <Presencia abierto={saldoInicialPara !== null}>
        {saldoInicialPara && <DialogoSaldoInicial
          key={saldoInicialPara.id}
          conductor={saldoInicialPara}
          onCerrar={() => setSaldoInicialPara(null)}
          onGuardado={() => {
            setSaldoInicialPara(null);
            avisar('Saldo inicial guardado');
            void refrescar();
          }}
        />}
      </Presencia>

      <Presencia abierto={movimientosDe !== null}>
        {movimientosDe && <PanelMovimientos conductor={movimientosDe} onCerrar={() => setMovimientosDe(null)} />}
      </Presencia>

      {codigoDe && (
        <DialogoCodigoAcceso
          key={codigoDe.acceso.codigo}
          conductor={codigoDe.conductor}
          acceso={codigoDe.acceso}
          onCerrar={() => setCodigoDe(null)}
        />
      )}

      <Presencia abierto={cuentaDe !== null}>
        {cuentaDe && <DialogoCuentaMicrosoft
          key={cuentaDe.id}
          conductor={cuentaDe}
          onCerrar={() => setCuentaDe(null)}
          onGuardado={() => {
            setCuentaDe(null);
            avisar('Cuenta de Microsoft 365 actualizada');
            void refrescar();
          }}
        />}
      </Presencia>
    </div>
  );
}

/** "Crear acceso" si no tiene; si tiene, "Restablecer acceso" (código nuevo) y "Quitar acceso". Los dos últimos piden confirmación. */
function BotonesAcceso({ conductor: c, ocupado, onDar, onQuitar }: { conductor: Conductor; ocupado: boolean; onDar: () => void; onQuitar: () => void }) {
  const tieneAcceso = (c.accesoApp?.estado ?? 'SinAcceso') !== 'SinAcceso';
  if (!tieneAcceso) {
    return (
      <Button size="sm" variant="secondary" disabled={ocupado} onClick={onDar}>
        Crear acceso
      </Button>
    );
  }
  return (
    <>
      <Button
        size="sm"
        variant="secondary"
        disabled={ocupado}
        onClick={() => {
          if (window.confirm(`¿Restablecer el acceso de ${c.nombreCompleto}? Sale un código nuevo, el anterior y su clave dejan de servir y se cierran las sesiones abiertas de su celular.`)) {
            onDar();
          }
        }}
      >
        Restablecer acceso
      </Button>
      <Button
        size="sm"
        variant="danger"
        disabled={ocupado}
        onClick={() => {
          if (window.confirm(`¿Quitarle el acceso a la app a ${c.nombreCompleto}? Su celular deja de entrar de inmediato. Lo que tenga sin enviar en el celular no llega.`)) {
            onQuitar();
          }
        }}
      >
        Quitar acceso
      </Button>
    </>
  );
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * Vincula al conductor con su cuenta de Microsoft 365 (solo Administrador). Con el id de objeto de
 * Entra se reconoce quién creó cada elemento en SharePoint; el UPN es solo para mostrar.
 */
function DialogoCuentaMicrosoft({ conductor, onCerrar, onGuardado }: { conductor: Conductor; onCerrar: () => void; onGuardado: () => void }) {
  const [entraObjectId, setEntraObjectId] = useState('');
  const [cuenta, setCuenta] = useState(conductor.cuentaMicrosoft ?? '');
  const [error, setError] = useState<string | null>(null);

  const guardar = useMutation({
    mutationFn: (datos: { entraObjectId: string | null; cuentaMicrosoft: string | null }) => vincularCuentaMicrosoft(conductor.id, datos),
    onSuccess: onGuardado,
    onError: (e) => setError(textoError(e)),
  });

  const idValido = GUID.test(entraObjectId.trim());
  const enviar = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    guardar.mutate({ entraObjectId: entraObjectId.trim(), cuentaMicrosoft: cuenta.trim() });
  };

  return (
    <form onSubmit={enviar} className="tarjeta p-5 space-y-3" aria-label="Cuenta de Microsoft 365">
      <div className="flex items-center justify-between">
        <h3 className="font-bold text-slate-900">Cuenta de Microsoft 365 de {conductor.codigo} · {conductor.nombreCompleto}</h3>
        <button type="button" onClick={onCerrar} className="boton-texto">
          Cerrar
        </button>
      </div>
      <p className="text-sm text-slate-600">
        {conductor.cuentaVinculada ? `Vinculada a ${conductor.cuentaMicrosoft}.` : 'Sin vincular: lo que cree en la app no se procesará.'}
      </p>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-2">
        <Input
          label="Id de objeto (Entra ID)"
          value={entraObjectId}
          data-sin-mayusculas
          maxLength={36}
          onChange={(e) => setEntraObjectId(e.target.value)}
          placeholder="00000000-0000-0000-0000-000000000000"
          helperText="Está en el perfil del usuario en el centro de administración de Entra."
          required
        />
        <Input
          label="Cuenta (UPN)"
          type="email"
          value={cuenta}
          onChange={(e) => setCuenta(e.target.value)}
          placeholder="conductor1@ejemplo.com"
          maxLength={200}
          required
        />
      </div>
      <div className="flex justify-end gap-2">
        {conductor.cuentaVinculada && (
          <Button
            type="button"
            variant="danger"
            isLoading={guardar.isPending}
            onClick={() => {
              if (window.confirm(`¿Desvincular la cuenta de ${conductor.nombreCompleto}?`)) {
                guardar.mutate({ entraObjectId: null, cuentaMicrosoft: null });
              }
            }}
          >
            Desvincular
          </Button>
        )}
        <Button type="submit" disabled={!idValido || !cuenta.trim()} isLoading={guardar.isPending}>
          Vincular cuenta
        </Button>
      </div>
    </form>
  );
}

function DialogoSaldoInicial({ conductor, onCerrar, onGuardado }: { conductor: Conductor; onCerrar: () => void; onGuardado: () => void }) {
  const [magnitud, setMagnitud] = useState(0);
  const [direccion, setDireccion] = useState<'EmpresaDebe' | 'ConductorDebe'>('EmpresaDebe');
  const [fechaCorte, setFechaCorte] = useState(hoyLocalISO());
  const [justificacion, setJustificacion] = useState('');
  const [error, setError] = useState<string | null>(null);

  const [clave, renovarClave] = useClaveIdempotencia();

  const mutacion = useMutation({
    mutationFn: () =>
      registrarSaldoInicial(
        conductor.id,
        {
          valor: direccion === 'EmpresaDebe' ? magnitud : -magnitud,
          fechaCorte,
          justificacion: justificacion.trim(),
        },
        clave
      ),
    onSuccess: () => {
      renovarClave();
      onGuardado();
    },
    onError: (e) => setError(textoError(e)),
  });

  return (
    <div className="bg-white border border-blue-200 rounded-xl p-5 space-y-4" data-testid="dialogo-saldo-inicial">
      <div className="flex items-center justify-between">
        <h3 className="font-bold text-slate-900">Saldo inicial de {conductor.nombreCompleto}</h3>
        <button onClick={onCerrar} className="boton-texto">
          Cerrar
        </button>
      </div>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      <div className="grid gap-3 sm:grid-cols-2">
        <MoneyInput label="Valor" value={magnitud} onChange={setMagnitud} />
        <label className="flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider">
          Dirección
          <select
            value={direccion}
            onChange={(e) => setDireccion(e.target.value as typeof direccion)}
            className="mt-1.5 campo px-3 py-2.5 text-sm"
            data-testid="direccion-saldo-inicial"
          >
            <option value="EmpresaDebe">La empresa le debe</option>
            <option value="ConductorDebe">El conductor debe</option>
          </select>
        </label>
        <Input
          label="Fecha de corte"
          type="date"
          value={fechaCorte}
          onChange={(e) => setFechaCorte(e.target.value)}
        />
        <Input
          label="Justificación"
          value={justificacion}
          onChange={(e) => setJustificacion(e.target.value)}
          maxLength={300}
          required
        />
      </div>
      <div className="flex justify-end gap-2">
        <Button variant="outline" onClick={onCerrar}>
          Cancelar
        </Button>
        <Button isLoading={mutacion.isPending} disabled={!justificacion.trim()} onClick={() => mutacion.mutate()}>
          Guardar saldo inicial
        </Button>
      </div>
    </div>
  );
}

function PanelMovimientos({ conductor, onCerrar }: { conductor: Conductor; onCerrar: () => void }) {
  const { data, isLoading } = useQuery({
    queryKey: ['conductores', conductor.id, 'movimientos'],
    queryFn: () => obtenerMovimientos(conductor.id),
  });

  return (
    <div className="tarjeta p-5 space-y-3">
      <div className="flex items-center justify-between">
        <h3 className="font-bold text-slate-900">Movimientos de {conductor.nombreCompleto}</h3>
        <button onClick={onCerrar} className="boton-texto">
          Cerrar
        </button>
      </div>
      <div className="overflow-x-auto">
        <table className="min-w-full text-xs">
          <thead className="bg-slate-50 text-left uppercase text-texto-suave">
            <tr>
              <th className="px-3 py-2">Fecha de corte</th>
              <th className="px-3 py-2">Tipo</th>
              <th className="px-3 py-2">Valor</th>
              <th className="px-3 py-2">Saldo resultante</th>
              <th className="px-3 py-2">Justificación</th>
            </tr>
          </thead>
          <tbody className="filas">
            {isLoading && <FilaEsqueleto columnas={5} filas={3} />}
            {data?.items.length === 0 && <FilaVacia columnas={5} icono={ReceiptText} titulo="Todavía no tiene movimientos" />}
            {data?.items.map((m) => (
              <tr key={m.id}>
                <td className="px-3 py-2 whitespace-nowrap">{m.fechaCorte}</td>
                <td className="px-3 py-2">{m.tipo}</td>
                <td className="px-3 py-2 font-mono">{describirSaldo(m.valor)}</td>
                <td className="px-3 py-2 font-mono">{describirSaldo(m.saldoResultante)}</td>
                <td className="px-3 py-2">{m.justificacion ?? '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
