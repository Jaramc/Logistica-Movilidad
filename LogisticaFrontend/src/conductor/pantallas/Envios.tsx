import { useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Camera, ImagePlus, RotateCcw, Trash2 } from 'lucide-react';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { conductorApi } from '../api/conductorApi';
import { mensajeDeError } from '../api/clienteConductor';
import { descartar, encolar, enviarPendiente, type NuevoPendiente } from '../cola/colaSinSenal';
import { Aviso, BotonGrande, Pantalla } from '../componentes/comunes';
import { enPesos } from '../componentes/formato';
import { navegar } from '../ruta';
import { claves } from '../api/clavesConsulta';
import { CATEGORIAS, MAXIMO_FOTOS, PAPEL_POR_CATEGORIA, TIPOS_NOVEDAD, TIPOS_PAPEL, problemaDeFoto } from './datosEnvios';

/** Envía de una vez lo que se acaba de guardar en la cola y dice qué pasó. */
async function guardarYEnviar(nuevo: NuevoPendiente): Promise<{ resultado: 'enviado' | 'sin-senal' } | { error: unknown }> {
  const pendiente = await encolar(nuevo);
  if (!navigator.onLine) return { resultado: 'sin-senal' };
  const envio = await enviarPendiente(pendiente);
  if (envio.resultado !== 'rechazado') return { resultado: envio.resultado };
  // Lo rechazó con el conductor mirando: se quita de la cola y se muestra el motivo en el formulario, para corregirlo.
  await descartar(pendiente.id);
  return { error: envio.error };
}

interface FotoElegida {
  archivo: File;
  /** Vista previa (blob:, permitido por la CSP). Se libera al quitar o repetir la foto. */
  url: string;
}

function Foto({ foto, onQuitar, onRepetir }: { foto: FotoElegida; onQuitar: () => void; onRepetir: () => void }) {
  return (
    <div className="overflow-hidden rounded-2xl border border-slate-200 bg-white">
      <img src={foto.url} alt="Foto del recibo" className="max-h-80 w-full bg-slate-100 object-contain" />
      <div className="grid grid-cols-2 gap-2 p-2">
        <button type="button" onClick={onRepetir} className="flex min-h-12 items-center justify-center gap-2 rounded-xl border-2 border-slate-300 font-bold text-slate-900">
          <RotateCcw className="h-5 w-5" aria-hidden="true" /> Repetir
        </button>
        <button type="button" onClick={onQuitar} className="flex min-h-12 items-center justify-center gap-2 rounded-xl border-2 border-rose-300 font-bold text-rose-900">
          <Trash2 className="h-5 w-5" aria-hidden="true" /> Quitar
        </button>
      </div>
    </div>
  );
}

export function AgregarGasto({ viajeId }: { viajeId: number }) {
  const cliente = useQueryClient();
  const viaje = useQuery({ queryKey: claves.viaje(viajeId), queryFn: () => conductorApi.viaje(viajeId), retry: false });
  const [categoria, setCategoria] = useState<string | null>(null);
  const [papel, setPapel] = useState('');
  const [fotos, setFotos] = useState<FotoElegida[]>([]);
  const [valor, setValor] = useState(0);
  const [nombre, setNombre] = useState('');
  const [documento, setDocumento] = useState('');
  const [celular, setCelular] = useState('');
  const [nota, setNota] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);
  const [listo, setListo] = useState<'enviado' | 'sin-senal' | null>(null);
  const camara = useRef<HTMLInputElement>(null);
  const galeria = useRef<HTMLInputElement>(null);
  const reemplazar = useRef<number | null>(null);

  const elegirCategoria = (c: string) => {
    setCategoria(c);
    setPapel((p) => p || PAPEL_POR_CATEGORIA[c] || '');
  };

  const alElegirFotos = (e: React.ChangeEvent<HTMLInputElement>) => {
    const elegidas = Array.from(e.target.files ?? []);
    e.target.value = '';
    if (elegidas.length === 0) return;
    const problema = elegidas.map(problemaDeFoto).find(Boolean);
    if (problema) return setError(problema);
    setError(null);
    const indice = reemplazar.current;
    reemplazar.current = null;
    const nuevas = elegidas.map((archivo) => ({ archivo, url: URL.createObjectURL(archivo) }));
    if (indice !== null) {
      URL.revokeObjectURL(fotos[indice]?.url ?? '');
      setFotos(fotos.map((f, i) => (i === indice ? nuevas[0]! : f)));
    } else {
      nuevas.slice(MAXIMO_FOTOS - fotos.length).forEach((f) => URL.revokeObjectURL(f.url));
      setFotos([...fotos, ...nuevas.slice(0, MAXIMO_FOTOS - fotos.length)]);
    }
  };

  const quitarFoto = (indice: number) => {
    URL.revokeObjectURL(fotos[indice]?.url ?? '');
    setFotos(fotos.filter((_, i) => i !== indice));
  };

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    if (!categoria) return setError('Elige el tipo de gasto.');
    if (fotos.length === 0) return setError('Toma la foto del recibo.');
    if (valor <= 0) return setError('Escribe el valor del gasto.');
    if (!papel) return setError('Elige qué papel te dieron.');
    setError(null);
    setEnviando(true);
    try {
      const salida = await guardarYEnviar({
        tipo: 'gasto',
        viajeId,
        fotos: fotos.map((f) => f.archivo),
        campos: {
          tipo: papel, categoria, valor: String(valor), nombreVendedor: nombre.trim(), documentoVendedor: documento.trim(),
          celularVendedor: celular.trim(), nota: nota.trim(),
        },
        resumen: `${categoria} · ${enPesos(valor)} · viaje ${viaje.data?.placa ?? viajeId}`,
      });
      if ('error' in salida) {
        setError(mensajeDeError(salida.error, 'La oficina no pudo recibir este gasto.'));
        return;
      }
      setListo(salida.resultado);
      void cliente.invalidateQueries({ queryKey: claves.viaje(viajeId) });
      void cliente.invalidateQueries({ queryKey: claves.viajes });
    } catch {
      setError('No pudimos guardar el gasto en este celular. Revisa que tengas espacio libre.');
    } finally {
      setEnviando(false);
    }
  };

  if (listo) {
    return (
      <Pantalla titulo="Gasto guardado">
        <Aviso tipo={listo === 'enviado' ? 'exito' : 'alerta'}>
          {listo === 'enviado'
            ? 'Listo. La oficina recibió tu gasto.'
            : 'No hay señal. Guardamos el gasto en este celular y lo enviaremos solo cuando vuelva la señal.'}
        </Aviso>
        <div className="mt-6 space-y-3">
          <BotonGrande onClick={() => navegar({ nombre: 'gasto', viajeId }, true)}>Agregar otro gasto</BotonGrande>
          <BotonGrande variante="secundario" onClick={() => navegar({ nombre: 'viaje', id: viajeId }, true)}>Ver el viaje</BotonGrande>
        </div>
      </Pantalla>
    );
  }

  return (
    <Pantalla titulo="Agregar gasto" volverA={{ nombre: 'viaje', id: viajeId }}>
      {viaje.data && <p className="-mt-2 mb-4 text-base text-slate-700">Viaje {viaje.data.placa} · {viaje.data.origen} → {viaje.data.destino}</p>}
      <form onSubmit={(e) => void enviar(e)} className="space-y-5" noValidate>
        <fieldset>
          <legend className="mb-2 text-xs font-bold uppercase tracking-wider text-slate-600">Tipo de gasto</legend>
          <div className="grid grid-cols-2 gap-3">
            {CATEGORIAS.map((c) => (
              <button
                key={c}
                type="button"
                aria-pressed={categoria === c}
                onClick={() => elegirCategoria(c)}
                className={`min-h-16 rounded-2xl border-2 text-lg font-bold ${categoria === c ? 'border-marca bg-marca text-white' : 'border-slate-300 bg-white text-slate-900'}`}
              >
                {c}
              </button>
            ))}
          </div>
        </fieldset>

        <div>
          <p className="mb-2 text-xs font-bold uppercase tracking-wider text-slate-600">Foto del recibo</p>
          <div className="space-y-3">
            {fotos.map((f, i) => (
              <Foto
                key={f.url}
                foto={f}
                onQuitar={() => quitarFoto(i)}
                onRepetir={() => {
                  reemplazar.current = i;
                  camara.current?.click();
                }}
              />
            ))}
          </div>
          {fotos.length < MAXIMO_FOTOS && (
            <div className="mt-3 grid grid-cols-2 gap-3">
              <BotonGrande icono={<Camera className="h-6 w-6" aria-hidden="true" />} onClick={() => camara.current?.click()}>
                {fotos.length === 0 ? 'Tomar foto' : 'Otra foto'}
              </BotonGrande>
              <BotonGrande variante="secundario" icono={<ImagePlus className="h-6 w-6" aria-hidden="true" />} onClick={() => galeria.current?.click()}>
                Elegir de la galería
              </BotonGrande>
            </div>
          )}
          {/* La cámara nativa del celular: no necesita permisos de cámara en la página (Permissions-Policy camera=()). */}
          <input ref={camara} type="file" accept="image/*" capture="environment" className="hidden" onChange={alElegirFotos} data-testid="foto-camara" />
          <input ref={galeria} type="file" accept="image/*" className="hidden" onChange={alElegirFotos} data-testid="foto-galeria" />
        </div>

        <MoneyInput label="Valor" value={valor} onChange={setValor} inputMode="numeric" className="h-14 text-2xl" />

        <div>
          <label htmlFor="papel" className="mb-1.5 block text-xs font-bold uppercase tracking-wider text-slate-600">¿Qué te dieron?</label>
          <select id="papel" value={papel} onChange={(e) => setPapel(e.target.value)} className="campo px-3 h-14 w-full text-lg">
            <option value="">Elige una opción</option>
            {TIPOS_PAPEL.map((t) => <option key={t.valor} value={t.valor}>{t.texto}</option>)}
          </select>
        </div>

        <Input label="¿Quién te cobró?" value={nombre} onChange={(e) => setNombre(e.target.value)} className="h-14 text-lg" maxLength={200} />
        <Input label="Cédula o NIT de quien cobró" value={documento} onChange={(e) => setDocumento(e.target.value)} inputMode="numeric" className="h-14 text-lg" maxLength={20} />
        <Input label="Celular de quien cobró" value={celular} onChange={(e) => setCelular(e.target.value.replace(/[^\d+ ]/g, ''))} inputMode="tel" type="tel" className="h-14 text-lg" maxLength={20} />
        <div>
          <label htmlFor="nota" className="mb-1.5 block text-xs font-bold uppercase tracking-wider text-slate-600">Nota (opcional)</label>
          <textarea id="nota" value={nota} onChange={(e) => setNota(e.target.value)} maxLength={500} rows={3} className="campo px-3 w-full p-3 text-lg" />
        </div>
        {error && <Aviso tipo="error">{error}</Aviso>}
        <BotonGrande type="submit" cargando={enviando}>Enviar gasto</BotonGrande>
      </form>
    </Pantalla>
  );
}

export function ReportarNovedad({ viajeId }: { viajeId?: number }) {
  const cliente = useQueryClient();
  const viajes = useQuery({ queryKey: claves.viajes, queryFn: () => conductorApi.viajes(1) });
  const reportes = useQuery({ queryKey: claves.reportes, queryFn: conductorApi.reportes });
  const [tipo, setTipo] = useState('');
  const [viaje, setViaje] = useState(viajeId ? String(viajeId) : '');
  const [valor, setValor] = useState(0);
  const [nota, setNota] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [enviando, setEnviando] = useState(false);
  const [listo, setListo] = useState<'enviado' | 'sin-senal' | null>(null);

  const enviar = async (e: FormEvent) => {
    e.preventDefault();
    if (!tipo) return setError('Elige el tipo de novedad.');
    if (!nota.trim()) return setError('Cuéntanos qué pasó.');
    setError(null);
    setEnviando(true);
    try {
      const textoTipo = TIPOS_NOVEDAD.find((t) => t.valor === tipo)?.texto ?? 'Novedad';
      const salida = await guardarYEnviar({
        tipo: 'reporte',
        cuerpo: { tipo, viajeId: viaje ? Number(viaje) : null, valor: valor > 0 ? valor : null, nota: nota.trim() },
        resumen: `${textoTipo}${valor > 0 ? ` · ${enPesos(valor)}` : ''}`,
      });
      if ('error' in salida) return setError(mensajeDeError(salida.error, 'La oficina no pudo recibir la novedad.'));
      setListo(salida.resultado);
      void cliente.invalidateQueries({ queryKey: claves.reportes });
    } catch {
      setError('No pudimos guardar la novedad en este celular.');
    } finally {
      setEnviando(false);
    }
  };

  if (listo) {
    return (
      <Pantalla titulo="Novedad guardada">
        <Aviso tipo={listo === 'enviado' ? 'exito' : 'alerta'}>
          {listo === 'enviado' ? 'Listo. La oficina recibió tu novedad.' : 'No hay señal. La enviaremos sola cuando vuelva la señal.'}
        </Aviso>
        <div className="mt-6"><BotonGrande onClick={() => navegar({ nombre: 'inicio' })}>Ir al inicio</BotonGrande></div>
      </Pantalla>
    );
  }

  return (
    <Pantalla titulo="Reportar novedad" volverA={{ nombre: 'inicio' }}>
      <form onSubmit={(e) => void enviar(e)} className="space-y-5" noValidate>
        <fieldset>
          <legend className="mb-2 text-xs font-bold uppercase tracking-wider text-slate-600">¿Qué pasó?</legend>
          <div className="space-y-3">
            {TIPOS_NOVEDAD.map((t) => (
              <button key={t.valor} type="button" aria-pressed={tipo === t.valor} onClick={() => setTipo(t.valor)}
                className={`min-h-14 w-full rounded-2xl border-2 px-4 text-left text-lg font-bold ${tipo === t.valor ? 'border-marca bg-marca text-white' : 'border-slate-300 bg-white text-slate-900'}`}>
                {t.texto}
              </button>
            ))}
          </div>
        </fieldset>
        <div>
          <label htmlFor="viaje" className="mb-1.5 block text-xs font-bold uppercase tracking-wider text-slate-600">Viaje (opcional)</label>
          <select id="viaje" value={viaje} onChange={(e) => setViaje(e.target.value)} className="campo px-3 h-14 w-full text-lg">
            <option value="">Sin viaje</option>
            {viajes.data?.items.map((v) => <option key={v.id} value={v.id}>{v.placa} · {v.origen} → {v.destino}</option>)}
          </select>
        </div>
        <MoneyInput label="Valor (opcional)" value={valor} onChange={setValor} inputMode="numeric" className="h-14 text-xl" />
        <div>
          <label htmlFor="nota-novedad" className="mb-1.5 block text-xs font-bold uppercase tracking-wider text-slate-600">Cuéntanos qué pasó</label>
          <textarea id="nota-novedad" value={nota} onChange={(e) => setNota(e.target.value)} maxLength={1000} rows={4} className="campo px-3 w-full p-3 text-lg" />
        </div>
        {error && <Aviso tipo="error">{error}</Aviso>}
        <BotonGrande type="submit" cargando={enviando}>Enviar novedad</BotonGrande>
      </form>
      {reportes.data && reportes.data.length > 0 && (
        <>
          <h2 className="mt-8 text-xl font-bold text-slate-900">Tus novedades</h2>
          <ul className="mt-3 space-y-3">
            {reportes.data.map((r) => (
              <li key={r.id} className="rounded-2xl border border-slate-200 bg-white p-4">
                <p className="font-bold text-slate-900">
                  {TIPOS_NOVEDAD.find((t) => t.valor === r.tipo)?.texto ?? 'Novedad'} · {r.estado === 'Atendido' ? 'Respondida' : 'Pendiente'}
                </p>
                {r.nota && <p className="text-base text-slate-700">{r.nota}</p>}
                {r.respuesta && <p className="mt-1 text-base font-medium text-blue-900">Oficina: {r.respuesta}</p>}
              </li>
            ))}
          </ul>
        </>
      )}
    </Pantalla>
  );
}
