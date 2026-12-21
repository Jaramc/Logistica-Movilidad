import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { FileDown, KeyRound, LogOut } from 'lucide-react';
import { conductorApi, type SesionConductor } from '../api/conductorApi';
import { mensajeDeError } from '../api/clienteConductor';
import type { Pendiente } from '../cola/colaSinSenal';
import { Aviso, BotonGrande, Cargando, Pantalla, Tarjeta } from '../componentes/comunes';
import { descargar, fechaCorta } from '../componentes/formato';
import { CambiarClave } from './Acceso';
import { claves } from '../api/clavesConsulta';

export function Perfil({ sesion, pendientes, onSalir }: {
  sesion: SesionConductor;
  pendientes: Pendiente[];
  onSalir: (borrarPendientes: boolean) => Promise<void>;
}) {
  const perfil = useQuery({ queryKey: claves.perfil, queryFn: conductorApi.perfil });
  const viajes = useQuery({ queryKey: claves.viajes, queryFn: () => conductorApi.viajes(1) });
  const [cambiandoClave, setCambiandoClave] = useState(false);
  const [confirmarSalida, setConfirmarSalida] = useState(false);
  const [saliendo, setSaliendo] = useState(false);
  const [aviso, setAviso] = useState<{ tipo: 'error' | 'exito'; texto: string } | null>(null);
  const [bajando, setBajando] = useState<number | null>(null);
  const aprobados = viajes.data?.items.filter((v) => v.estado === 'Aprobado') ?? [];

  const salir = async () => {
    if (pendientes.length > 0 && !confirmarSalida) {
      setConfirmarSalida(true);
      return;
    }
    setSaliendo(true);
    try {
      await onSalir(pendientes.length > 0);
    } finally {
      setSaliendo(false);
    }
  };

  const bajar = async (id: number) => {
    setBajando(id);
    try {
      descargar(await conductorApi.liquidacion(id), `liquidacion-viaje-${id}.pdf`);
    } catch (err) {
      setAviso({ tipo: 'error', texto: mensajeDeError(err, 'Ese viaje todavía no tiene liquidación.') });
    } finally {
      setBajando(null);
    }
  };

  if (cambiandoClave) {
    return (
      <Pantalla titulo="Cambiar clave">
        <CambiarClave
          sesion={sesion}
          cedula={null}
          pedirActual
          onCancelar={() => setCambiandoClave(false)}
          onListo={() => {
            setCambiandoClave(false);
            setAviso({ tipo: 'exito', texto: 'Listo. Tu clave cambió y cerramos tu sesión en los otros celulares.' });
          }}
        />
      </Pantalla>
    );
  }

  return (
    <Pantalla titulo="Mi perfil">
      <div className="space-y-4">
        {perfil.isPending && <Cargando />}
        {perfil.data && (
          <Tarjeta>
            <p className="text-xl font-bold text-slate-900">{perfil.data.nombre}</p>
            <p className="text-base text-slate-600">Código {perfil.data.codigo}</p>
            <p className="mt-3 text-sm font-bold uppercase tracking-wider text-slate-600">Tu saldo</p>
            <p className="text-2xl font-extrabold text-slate-900">{perfil.data.saldoTexto}</p>
            {perfil.data.consentimientoAceptadoEn && (
              <p className="mt-3 text-sm text-slate-600">Autorizaste el tratamiento de tus datos el {fechaCorta(perfil.data.consentimientoAceptadoEn)}.</p>
            )}
          </Tarjeta>
        )}
        {aviso && <Aviso tipo={aviso.tipo}>{aviso.texto}</Aviso>}
        <h2 className="pt-2 text-xl font-bold text-slate-900">Liquidaciones</h2>
        {viajes.isSuccess && aprobados.length === 0 && <p className="text-base text-slate-700">Cuando la oficina apruebe un viaje, aquí podrás bajar su liquidación.</p>}
        {aprobados.map((v) => (
          <BotonGrande key={v.id} variante="secundario" cargando={bajando === v.id} icono={<FileDown className="h-6 w-6" aria-hidden="true" />} onClick={() => void bajar(v.id)}>
            {v.placa} · {fechaCorta(v.fechaInicio)}
          </BotonGrande>
        ))}
        <div className="space-y-3 pt-4">
          <BotonGrande variante="secundario" icono={<KeyRound className="h-6 w-6" aria-hidden="true" />} onClick={() => setCambiandoClave(true)}>
            Cambiar clave
          </BotonGrande>
          {confirmarSalida && (
            <Aviso tipo="alerta">
              Tienes {pendientes.length} {pendientes.length === 1 ? 'envío que todavía no sale' : 'envíos que todavía no salen'}.
              Si cierras sesión se borran de este celular y la oficina no los recibirá.
            </Aviso>
          )}
          <BotonGrande variante="peligro" cargando={saliendo} icono={<LogOut className="h-6 w-6" aria-hidden="true" />} onClick={() => void salir()}>
            {confirmarSalida ? 'Sí, borrar y cerrar sesión' : 'Cerrar sesión'}
          </BotonGrande>
          {confirmarSalida && <BotonGrande variante="secundario" onClick={() => setConfirmarSalida(false)}>No, quedarme</BotonGrande>}
        </div>
      </div>
    </Pantalla>
  );
}
