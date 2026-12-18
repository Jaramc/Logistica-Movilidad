import { useState, type FormEvent } from 'react';
import { ApiError } from '../../../api/types';
import { Alert } from '../../../components/ui/Alert';
import { Button } from '../../../components/ui/Button';
import { Input } from '../../../components/ui/Input';
import { PasswordInput } from '../../../components/ui/PasswordInput';
import { regenerarCodigos } from '../authApi';
import { useSesion } from '../sesionContext';
import { CodigosRecuperacionLista } from './CodigosRecuperacionLista';
import { FotoPerfil } from './FotoPerfil';

type Metodo = 'password' | 'codigo';

/** Cuenta propia, para cualquier rol: códigos de recuperación nuevos. */
export function MiCuentaPage() {
  const { usuario } = useSesion();
  const [metodo, setMetodo] = useState<Metodo>('password');
  const [valor, setValor] = useState('');
  const [codigos, setCodigos] = useState<string[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);

  const elegir = (nuevo: Metodo) => {
    setMetodo(nuevo);
    setValor('');
    setError(null);
  };

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    setEnviando(true);
    try {
      const r = await regenerarCodigos(metodo === 'password' ? { password: valor } : { codigo: valor });
      setCodigos(r.codigos);
    } catch (err) {
      const campos = err instanceof ApiError && err.fieldErrors ? Object.values(err.fieldErrors).flat().join(' ') : '';
      setError(campos || (err instanceof ApiError ? err.getMensajeUsuario() : 'No se pudieron generar los códigos.'));
    } finally {
      setValor(''); // la contraseña no se queda en memoria
      setEnviando(false);
    }
  };

  const listo = metodo === 'password' ? valor !== '' : valor.replace(/\D/g, '').length === 6;

  return (
    <div className="max-w-xl mx-auto px-4 py-8 space-y-6">
      <div>
        <h2 className="text-2xl font-bold text-slate-900">Mi cuenta</h2>
        <p className="text-sm text-slate-600">{usuario?.email}</p>
      </div>

      {usuario && <FotoPerfil usuario={usuario} />}

      <section aria-labelledby="titulo-codigos" className="tarjeta p-5 space-y-4">
        <h3 id="titulo-codigos" className="font-semibold text-slate-900">
          Códigos de recuperación
        </h3>
        {codigos ? (
          <CodigosRecuperacionLista codigos={codigos} onContinuar={() => setCodigos(null)} />
        ) : (
          <form onSubmit={enviar} className="space-y-4" noValidate>
            <p className="text-sm text-slate-600">
              Sirven para entrar si pierde el teléfono. Al generar 10 nuevos, los anteriores dejan de servir. Confirme primero que
              es usted.
            </p>
            {error && <Alert variant="error">{error}</Alert>}
            <fieldset className="flex gap-4 text-sm text-slate-700">
              <legend className="sr-only">Cómo confirmar</legend>
              <label className="flex items-center gap-2">
                <input type="radio" name="metodo" checked={metodo === 'password'} onChange={() => elegir('password')} />
                Con mi contraseña
              </label>
              <label className="flex items-center gap-2">
                <input type="radio" name="metodo" checked={metodo === 'codigo'} onChange={() => elegir('codigo')} />
                Con un código de la app autenticadora
              </label>
            </fieldset>
            {metodo === 'password' ? (
              <PasswordInput key="password" label="Contraseña" autoComplete="current-password" value={valor}
                onChange={(e) => setValor(e.target.value)} maxLength={128} required />
            ) : (
              <Input key="codigo" label="Código de 6 dígitos" inputMode="numeric" autoComplete="one-time-code" value={valor}
                onChange={(e) => setValor(e.target.value)} maxLength={7} required />
            )}
            <Button type="submit" isLoading={enviando} disabled={!listo}>
              Generar códigos nuevos
            </Button>
          </form>
        )}
      </section>
    </div>
  );
}
