import { useRef, useState, type ChangeEvent } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { ImageUp, Trash2 } from 'lucide-react';
import { ApiError } from '../../../api/types';
import { Alert } from '../../../components/ui/Alert';
import { Avatar } from '../../../components/ui/Avatar';
import { useAvisar } from '../../../components/ui/avisosContext';
import { Button } from '../../../components/ui/Button';
import { quitarFoto, subirFoto, type UsuarioActual } from '../authApi';
import { useSesion } from '../sesionContext';
import { AjustarFoto } from './AjustarFoto';

const TIPOS = ['image/jpeg', 'image/png', 'image/webp'];
/** De la foto original, que no se sube: al servidor solo va el recorte, muy por debajo de su límite de 2 MB. */
const TAMANO_MAXIMO = 15 * 1024 * 1024;
const NO_SE_ABRE = 'No se pudo abrir la foto. Pruebe con otra.';

async function abrirFoto(archivo: File): Promise<HTMLImageElement> {
  const url = URL.createObjectURL(archivo);
  try {
    const imagen = new Image();
    imagen.src = url;
    await imagen.decode();
    return imagen;
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** Foto propia. Estas comprobaciones ahorran una subida inútil; la que cuenta es la del servidor, que mira el contenido. */
export function FotoPerfil({ usuario }: { usuario: UsuarioActual }) {
  const { refrescar } = useSesion();
  const queryClient = useQueryClient();
  const avisar = useAvisar();
  const selector = useRef<HTMLInputElement>(null);
  const [error, setError] = useState<string | null>(null);
  const [porAjustar, setPorAjustar] = useState<HTMLImageElement | null>(null);

  const alTerminar = async (texto: string) => {
    await refrescar();
    setPorAjustar(null);
    void queryClient.invalidateQueries({ queryKey: ['usuarios'] });
    void queryClient.invalidateQueries({ queryKey: ['auditoria'] });
    avisar(texto);
  };
  const onError = (e: unknown) => {
    if (!(e instanceof ApiError)) return setError('No se pudo cambiar la foto. Intente de nuevo.');
    // El texto general de estos códigos habla de planillas; el detalle del servidor, de la foto.
    setError([413, 415, 422].includes(e.status) && e.detail ? e.detail : e.getMensajeUsuario());
  };
  const subir = useMutation({ mutationFn: (archivo: File) => subirFoto(usuario.id, archivo), onSuccess: () => alTerminar('Su foto quedó guardada'), onError });
  const quitar = useMutation({ mutationFn: () => quitarFoto(usuario.id), onSuccess: () => alTerminar('Su foto se quitó'), onError });
  const ocupado = subir.isPending || quitar.isPending;

  const elegir = async (e: ChangeEvent<HTMLInputElement>) => {
    const archivo = e.target.files?.[0];
    e.target.value = ''; // permite volver a elegir el mismo archivo
    if (!archivo) return;
    if (!TIPOS.includes(archivo.type)) return setError('La foto debe ser JPEG, PNG o WebP.');
    if (archivo.size > TAMANO_MAXIMO) return setError('La foto supera los 15 MB.');
    setError(null);
    try {
      setPorAjustar(await abrirFoto(archivo));
    } catch {
      setError(NO_SE_ABRE);
    }
  };

  return (
    <section aria-labelledby="titulo-perfil" className="tarjeta p-5 space-y-4">
      <h3 id="titulo-perfil" className="font-semibold text-slate-900">
        Mi perfil
      </h3>
      {error && (
        <Alert variant="error" onDismiss={() => setError(null)}>
          {error}
        </Alert>
      )}
      {porAjustar ? (
        <AjustarFoto foto={porAjustar} guardando={subir.isPending} onGuardar={(recorte) => { setError(null); subir.mutate(recorte); }}
          onCancelar={() => { setError(null); setPorAjustar(null); }} onError={() => setError(NO_SE_ABRE)} />
      ) : (
      <div className="flex flex-wrap items-center gap-5">
        <Avatar key={usuario.foto} usuarioId={usuario.id} nombre={usuario.nombreCompleto} foto={usuario.foto} tamano="lg"
          etiqueta={usuario.foto ? 'Su foto de perfil' : 'Sin foto: se muestran sus iniciales'} className="animate-aparecer" />
        <div className="space-y-3">
          <div>
            <p className="font-semibold text-slate-900">{usuario.nombreCompleto}</p>
            <p className="text-sm text-texto-suave">JPEG, PNG o WebP de hasta 15 MB. Antes de guardarla puede moverla, acercarla o alejarla.</p>
          </div>
          <div className="flex flex-wrap gap-2">
            <input ref={selector} type="file" accept={TIPOS.join(',')} onChange={(e) => void elegir(e)} className="sr-only" tabIndex={-1} aria-label="Elegir foto" />
            <Button size="sm" disabled={ocupado} leftIcon={<ImageUp className="h-4 w-4" aria-hidden="true" />} onClick={() => selector.current?.click()}>
              {usuario.foto ? 'Cambiar foto' : 'Subir foto'}
            </Button>
            {usuario.foto && (
              <Button size="sm" variant="outline" isLoading={quitar.isPending} disabled={ocupado} leftIcon={<Trash2 className="h-4 w-4" aria-hidden="true" />}
                onClick={() => { setError(null); quitar.mutate(); }}>
                Quitar foto
              </Button>
            )}
          </div>
        </div>
      </div>
      )}
    </section>
  );
}
