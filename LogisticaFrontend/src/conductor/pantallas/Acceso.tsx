import { useEffect, useState, type FormEvent } from 'react';
import { Check, Circle, Phone } from 'lucide-react';
import { Input } from '../../components/ui/Input';
import { PasswordInput } from '../../components/ui/PasswordInput';
import { conductorApi, type Consentimiento, type SesionConductor } from '../api/conductorApi';
import { mensajeDeError } from '../api/clienteConductor';
import { Aviso, BotonGrande, Cargando, Tarjeta } from '../componentes/comunes';
import { ApiError } from '../../api/types';
import { requisitosClave } from './requisitosClave';

function Marco({ titulo, children }: { titulo: string; children: React.ReactNode }) {
  return (
    <main className="mx-auto flex min-h-dvh w-full max-w-md flex-col justify-center px-5 py-8">
      <p className="mb-1 text-center text-sm font-bold uppercase tracking-wider text-marca">Viajes Conductores</p>
      <h1 className="mb-6 text-center text-3xl font-extrabold text-slate-900">{titulo}</h1>
      {children}
    </main>
  );
}

export function Ingresar({ onIngreso }: { onIngreso: (sesion: SesionConductor, cedula: string) => void }) {
  const [cedula, setCedula] = useState('');
  const [clave, setClave] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    if (!cedula || !clave) {
      setError('Escribe tu cédula y tu clave.');
      return;
    }
    setEnviando(true);
    setError(null);
    try {
      onIngreso(await conductorApi.ingresar(cedula, clave), cedula);
    } catch (err) {
      setError(mensajeDeError(err, 'Cédula o clave incorrecta.'));
      setClave('');
    } finally {
      setEnviando(false);
    }
  };

  return (
    <Marco titulo="Ingresar">
      <form onSubmit={(e) => void enviar(e)} className="space-y-5" noValidate>
        <Input
          label="Cédula"
          name="cedula"
          inputMode="numeric"
          autoComplete="username"
          pattern="[0-9]*"
          maxLength={12}
          value={cedula}
          onChange={(e) => setCedula(e.target.value.replace(/\D/g, ''))}
          className="h-14 text-xl"
        />
        <PasswordInput
          label="Clave"
          name="clave"
          autoComplete="current-password"
          value={clave}
          onChange={(e) => setClave(e.target.value)}
          className="h-14 text-xl"
          helperText="La primera vez, escribe el código que te dio la oficina."
        />
        {error && <Aviso tipo="error">{error}</Aviso>}
        <BotonGrande type="submit" cargando={enviando}>Ingresar</BotonGrande>
      </form>
      <p className="mt-8 flex items-center justify-center gap-2 text-center text-base text-slate-700">
        <Phone className="h-5 w-5" aria-hidden="true" />
        ¿Olvidaste tu clave? Llama a la oficina.
      </p>
    </Marco>
  );
}

export function CambiarClave({ sesion, cedula, pedirActual, onListo, onCancelar }: {
  sesion: SesionConductor;
  cedula: string | null;
  pedirActual: boolean;
  onListo: (sesion: SesionConductor) => void;
  onCancelar?: () => void;
}) {
  const [actual, setActual] = useState('');
  const [nueva, setNueva] = useState('');
  const [repetida, setRepetida] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);
  const requisitos = requisitosClave(nueva, cedula, sesion.nombre);
  const cumpleTodo = requisitos.every((r) => r.cumple);

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    if (!cumpleTodo) return setError('Tu clave todavía no cumple todos los requisitos.');
    if (nueva !== repetida) return setError('Las dos claves no son iguales.');
    setEnviando(true);
    setError(null);
    try {
      onListo(await conductorApi.cambiarClave(nueva, pedirActual ? actual : undefined));
    } catch (err) {
      const campos = err instanceof ApiError ? Object.values(err.fieldErrors ?? {}).flat() : [];
      setError(campos.length ? campos.join(' ') : mensajeDeError(err));
    } finally {
      setEnviando(false);
    }
  };

  const formulario = (
    <form onSubmit={(e) => void enviar(e)} className="space-y-5" noValidate>
      {!pedirActual && <p className="text-lg text-slate-700">Hola, {sesion.nombre}. Crea una clave que solo tú conozcas.</p>}
      {pedirActual && (
        <PasswordInput label="Clave actual" name="claveActual" autoComplete="current-password"
          value={actual} onChange={(e) => setActual(e.target.value)} className="h-14 text-xl" />
      )}
      <PasswordInput label="Clave nueva" name="claveNueva" autoComplete="new-password"
        value={nueva} onChange={(e) => setNueva(e.target.value)} className="h-14 text-xl" />
      <ul className="space-y-1.5" aria-label="Requisitos de la clave">
        {requisitos.map((r) => (
          <li key={r.texto} className={`flex items-center gap-2 text-base font-medium ${r.cumple ? 'text-emerald-800' : 'text-slate-600'}`}>
            {r.cumple ? <Check className="h-5 w-5" aria-hidden="true" /> : <Circle className="h-5 w-5" aria-hidden="true" />}
            {r.texto}
            <span className="sr-only">{r.cumple ? ' (cumple)' : ' (falta)'}</span>
          </li>
        ))}
      </ul>
      <PasswordInput label="Repite la clave nueva" name="claveRepetida" autoComplete="new-password"
        value={repetida} onChange={(e) => setRepetida(e.target.value)} className="h-14 text-xl" />
      {error && <Aviso tipo="error">{error}</Aviso>}
      <BotonGrande type="submit" cargando={enviando}>Guardar clave</BotonGrande>
      {onCancelar && <BotonGrande variante="secundario" onClick={onCancelar}>Cancelar</BotonGrande>}
    </form>
  );
  return pedirActual ? formulario : <Marco titulo="Crea tu clave">{formulario}</Marco>;
}

export function AutorizacionDatos({ onAceptada }: { onAceptada: () => void }) {
  const [consentimiento, setConsentimiento] = useState<Consentimiento | null>(null);
  const [acepto, setAcepto] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);

  useEffect(() => {
    let vigente = true;
    conductorApi.consentimiento().then(
      (c) => vigente && setConsentimiento(c),
      (err) => vigente && setError(mensajeDeError(err)),
    );
    return () => {
      vigente = false;
    };
  }, []);

  const aceptar = async () => {
    if (!consentimiento) return;
    setEnviando(true);
    setError(null);
    try {
      await conductorApi.aceptarConsentimiento(consentimiento.version);
      onAceptada();
    } catch (err) {
      setError(mensajeDeError(err));
    } finally {
      setEnviando(false);
    }
  };

  return (
    <Marco titulo="Autorización de datos">
      {!consentimiento && !error && <Cargando />}
      {consentimiento && (
        <>
          <Tarjeta className="max-h-[50dvh] overflow-y-auto">
            <div className="whitespace-pre-wrap text-base leading-relaxed text-slate-800">{consentimiento.texto}</div>
          </Tarjeta>
          <label className="mt-5 flex items-start gap-3 text-lg font-medium text-slate-900">
            <input type="checkbox" className="mt-1 h-6 w-6 shrink-0" checked={acepto} onChange={(e) => setAcepto(e.target.checked)} />
            Leí y autorizo el tratamiento de mis datos personales.
          </label>
          <div className="mt-5">
            <BotonGrande onClick={() => void aceptar()} disabled={!acepto} cargando={enviando}>Aceptar y continuar</BotonGrande>
          </div>
        </>
      )}
      {error && <div className="mt-4"><Aviso tipo="error">{error}</Aviso></div>}
    </Marco>
  );
}
