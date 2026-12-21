import { useEffect, useRef, useState, type DragEvent } from 'react';
import { FileText, ImagePlus, RotateCw, Trash2, Upload } from 'lucide-react';
import { nuevaClaveIdempotencia } from '../../api/idempotencia';
import { ApiError } from '../../api/types';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { Input } from '../../components/ui/Input';
import { MoneyInput } from '../../components/ui/MoneyInput';
import { hoyLocalISO } from '../../lib/fechas';
import {
  CANALES,
  cargarSoporte,
  NOMBRE_CANAL,
  NOMBRE_TIPO,
  TIPOS,
  TIPOS_ARCHIVO,
  type CanalRecepcion,
  type TipoSoporte,
} from './soportesApi';
import { problemaArchivo, problemaGrupo } from './validacionCarga';

interface ArchivoLocal {
  id: string;
  archivo: File;
  /** URL local para la vista previa (solo imágenes). Se libera al quitarlo o al cerrar. */
  vista: string | null;
}

type EstadoCarga = 'pendiente' | 'subiendo' | 'listo' | 'error';

interface Grupo {
  id: string;
  archivos: ArchivoLocal[];
  tipo: TipoSoporte;
  valor: number;
  fecha: string;
  nota: string;
  estado: EstadoCarga;
  progreso: number;
  error: string | null;
  /** Una clave por soporte: un reintento del mismo envío no lo crea dos veces. */
  clave: string;
}

const SELECT = 'mt-1.5 campo px-3 py-2 text-sm normal-case font-normal';
const ETIQUETA = 'flex flex-col text-xs font-bold text-slate-600 uppercase tracking-wider';

function textoError(error: unknown): string {
  if (error instanceof ApiError) {
    const campos = error.fieldErrors ? Object.values(error.fieldErrors).flat().join(' ') : '';
    if (campos) return campos;
    if (error.status === 429) return error.getMensajeUsuario();
    return error.detail || error.title || 'No se pudo cargar el soporte.';
  }
  return 'No se pudo cargar el soporte.';
}

interface Props {
  viajeId: number;
  onCerrar: () => void;
  /** Se llama cada vez que un soporte queda cargado, para refrescar la lista. */
  onCargado: () => void;
}

/**
 * La oficina carga los soportes que el conductor mandó por WhatsApp, por correo o en papel. Cada archivo arrastrado
 * es un soporte; "Unir con el anterior" junta el frente y el respaldo. Se suben uno por uno, con su avance, y el que
 * falla se puede reintentar sin duplicar.
 */
export function AgregarSoportes({ viajeId, onCerrar, onCargado }: Props) {
  const [grupos, setGrupos] = useState<Grupo[]>([]);
  const [canal, setCanal] = useState<CanalRecepcion>('WhatsApp');
  const [avisos, setAvisos] = useState<string[]>([]);
  const [arrastrando, setArrastrando] = useState(false);
  const [subiendo, setSubiendo] = useState(false);
  const entrada = useRef<HTMLInputElement>(null);
  const vistas = useRef(new Set<string>());

  // Al cerrar se liberan las vistas previas.
  useEffect(() => {
    const abiertas = vistas.current;
    return () => abiertas.forEach((u) => URL.revokeObjectURL(u));
  }, []);

  const liberar = (archivos: ArchivoLocal[]) => {
    for (const a of archivos) {
      if (a.vista) {
        URL.revokeObjectURL(a.vista);
        vistas.current.delete(a.vista);
      }
    }
  };

  const agregar = (lista: FileList | File[]) => {
    const nuevos: Grupo[] = [];
    const problemas: string[] = [];
    for (const archivo of Array.from(lista)) {
      const problema = problemaArchivo(archivo);
      if (problema) {
        problemas.push(problema);
        continue;
      }
      const vista = archivo.type.startsWith('image/') ? URL.createObjectURL(archivo) : null;
      if (vista) vistas.current.add(vista);
      nuevos.push({
        id: crypto.randomUUID(),
        archivos: [{ id: crypto.randomUUID(), archivo, vista }],
        tipo: archivo.type === 'application/pdf' ? 'FacturaElectronica' : 'ReciboPOS',
        valor: 0,
        fecha: '',
        nota: '',
        estado: 'pendiente',
        progreso: 0,
        error: null,
        clave: nuevaClaveIdempotencia(),
      });
    }
    setAvisos(problemas);
    setGrupos((g) => [...g, ...nuevos]);
  };

  const cambiar = (id: string, cambio: Partial<Grupo>) =>
    setGrupos((gs) =>
      gs.map((g) =>
        g.id === id
          ? {
              ...g,
              ...cambio,
              // Si cambian los datos de uno que falló, el próximo envío es otro: clave nueva.
              ...(g.estado === 'error' && !('estado' in cambio) ? { clave: nuevaClaveIdempotencia(), estado: 'pendiente' as const, error: null } : {}),
            }
          : g,
      ),
    );

  const unirConAnterior = (indice: number) =>
    setGrupos((gs) => {
      if (indice === 0) return gs;
      const copia = [...gs];
      const [actual] = copia.splice(indice, 1);
      const anterior = copia[indice - 1];
      if (!actual || !anterior) return gs;
      copia[indice - 1] = { ...anterior, archivos: [...anterior.archivos, ...actual.archivos], clave: nuevaClaveIdempotencia() };
      return copia;
    });

  const separar = (grupoId: string, archivoId: string) =>
    setGrupos((gs) => {
      const i = gs.findIndex((g) => g.id === grupoId);
      const grupo = gs[i];
      const archivo = grupo?.archivos.find((a) => a.id === archivoId);
      if (!grupo || !archivo) return gs;
      const copia = [...gs];
      copia[i] = { ...grupo, archivos: grupo.archivos.filter((a) => a.id !== archivoId), clave: nuevaClaveIdempotencia() };
      copia.splice(i + 1, 0, { ...grupo, id: crypto.randomUUID(), archivos: [archivo], estado: 'pendiente', error: null, progreso: 0, clave: nuevaClaveIdempotencia() });
      return copia;
    });

  const quitarArchivo = (grupoId: string, archivoId: string) =>
    setGrupos((gs) =>
      gs.flatMap((g) => {
        if (g.id !== grupoId) return [g];
        liberar(g.archivos.filter((a) => a.id === archivoId));
        const archivos = g.archivos.filter((a) => a.id !== archivoId);
        return archivos.length === 0 ? [] : [{ ...g, archivos, clave: nuevaClaveIdempotencia() }];
      }),
    );

  const subir = async (g: Grupo) => {
    cambiar(g.id, { estado: 'subiendo', progreso: 0, error: null });
    try {
      await cargarSoporte(
        viajeId,
        { tipo: g.tipo, valorDeclarado: g.valor, fechaAproximada: g.fecha || null, canal, nota: g.nota.trim() || null },
        g.archivos.map((a) => a.archivo),
        g.clave,
        (progreso) => cambiar(g.id, { estado: 'subiendo', progreso }),
      );
      cambiar(g.id, { estado: 'listo', progreso: 1 });
      onCargado();
    } catch (e) {
      cambiar(g.id, { estado: 'error', error: textoError(e) });
    }
  };

  const subirTodos = async () => {
    setSubiendo(true);
    // De a uno: el servidor lee y compara cada soporte, y así el avance se entiende.
    for (const g of grupos.filter((x) => x.estado === 'pendiente' || x.estado === 'error')) {
      if (problemaGrupo(g)) continue;
      await subir(g);
    }
    setSubiendo(false);
  };

  const soltar = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setArrastrando(false);
    if (e.dataTransfer.files.length) agregar(e.dataTransfer.files);
  };

  const porSubir = grupos.filter((g) => g.estado === 'pendiente' || g.estado === 'error');
  const listos = porSubir.filter((g) => !problemaGrupo(g));
  const terminados = grupos.length > 0 && porSubir.length === 0 && !subiendo;

  return (
    <section className="tarjeta p-5 space-y-4" aria-label="Agregar soportes">
      <div className="flex items-center justify-between">
        <div>
          <h3 className="font-bold text-slate-900">Agregar soportes</h3>
          <p className="text-xs text-texto-suave">
            Los que el conductor mandó por WhatsApp, correo o en papel. Pasan por los mismos controles que los de la app y otra persona debe
            aceptarlos.
          </p>
        </div>
        <button type="button" onClick={onCerrar} className="boton-texto" disabled={subiendo}>
          Cerrar
        </button>
      </div>

      <label className={`${ETIQUETA} max-w-xs`}>
        ¿Cómo llegaron?
        <select value={canal} onChange={(e) => setCanal(e.target.value as CanalRecepcion)} className={SELECT} disabled={subiendo}>
          {CANALES.map((c) => (
            <option key={c} value={c}>
              {NOMBRE_CANAL[c]}
            </option>
          ))}
        </select>
      </label>

      <div
        role="button"
        tabIndex={0}
        aria-label="Arrastre aquí las fotos o los PDF, o haga clic para elegirlos"
        onClick={() => entrada.current?.click()}
        onKeyDown={(e) => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            entrada.current?.click();
          }
        }}
        onDragOver={(e) => {
          e.preventDefault();
          setArrastrando(true);
        }}
        onDragLeave={() => setArrastrando(false)}
        onDrop={soltar}
        className={`flex cursor-pointer flex-col items-center gap-2 rounded-lg border-2 border-dashed p-6 text-center text-sm transition-colors ${arrastrando ? 'border-marca bg-marca/5' : 'border-slate-300 hover:border-slate-400'}`}
      >
        <ImagePlus className="h-6 w-6 text-texto-suave" aria-hidden="true" />
        <span>Arrastre aquí las fotos o los PDF, o haga clic para elegirlos.</span>
        <span className="text-xs text-texto-suave">JPG, PNG, WebP o PDF · hasta 15 MB cada uno · hasta 4 archivos por soporte</span>
        <input
          ref={entrada}
          type="file"
          multiple
          accept={TIPOS_ARCHIVO.join(',')}
          className="sr-only"
          data-testid="entrada-soportes"
          onChange={(e) => {
            if (e.target.files) agregar(e.target.files);
            e.target.value = '';
          }}
        />
      </div>

      {avisos.length > 0 && (
        <Alert variant="warning" title="No se agregaron estos archivos" onDismiss={() => setAvisos([])}>
          <ul className="list-disc pl-4 space-y-1">
            {avisos.map((a) => (
              <li key={a}>{a}</li>
            ))}
          </ul>
        </Alert>
      )}

      <ol className="space-y-3">
        {grupos.map((g, i) => {
          const problema = problemaGrupo(g);
          const bloqueado = g.estado === 'subiendo' || g.estado === 'listo';
          return (
            <li key={g.id} className="rounded-lg border border-slate-200 p-3 space-y-3" data-testid="grupo-soporte">
              <div className="flex flex-wrap items-start gap-2">
                {g.archivos.map((a) => (
                  <figure key={a.id} className="relative w-20 text-[11px] text-texto-suave">
                    {a.vista ? (
                      <img src={a.vista} alt={`Vista previa de ${a.archivo.name}`} className="h-20 w-20 rounded-md border object-cover" />
                    ) : (
                      <span className="flex h-20 w-20 items-center justify-center rounded-md border bg-slate-50">
                        <FileText className="h-7 w-7" aria-label={`PDF ${a.archivo.name}`} />
                      </span>
                    )}
                    <figcaption className="truncate" title={a.archivo.name}>
                      {a.archivo.name}
                    </figcaption>
                    {!bloqueado && (
                      <span className="flex gap-1">
                        {g.archivos.length > 1 && (
                          <button type="button" className="boton-texto text-[11px]" onClick={() => separar(g.id, a.id)}>
                            Separar
                          </button>
                        )}
                        <button
                          type="button"
                          className="boton-texto text-[11px]"
                          aria-label={`Quitar ${a.archivo.name}`}
                          onClick={() => quitarArchivo(g.id, a.id)}
                        >
                          <Trash2 className="h-3 w-3" aria-hidden="true" />
                        </button>
                      </span>
                    )}
                  </figure>
                ))}
                {i > 0 && !bloqueado && grupos[i - 1]?.estado !== 'listo' && grupos[i - 1]?.estado !== 'subiendo' && (
                  <Button size="sm" variant="outline" onClick={() => unirConAnterior(i)}>
                    Unir con el anterior (frente y respaldo)
                  </Button>
                )}
              </div>

              <div className="grid gap-3 sm:grid-cols-4">
                <label className={ETIQUETA}>
                  Tipo
                  <select value={g.tipo} onChange={(e) => cambiar(g.id, { tipo: e.target.value as TipoSoporte })} className={SELECT} disabled={bloqueado}>
                    {TIPOS.map((t) => (
                      <option key={t} value={t}>
                        {NOMBRE_TIPO[t]}
                      </option>
                    ))}
                  </select>
                </label>
                <MoneyInput label="Valor que declaró el conductor" value={g.valor} onChange={(valor) => cambiar(g.id, { valor })} disabled={bloqueado} />
                <Input
                  label="Fecha del gasto (aproximada)"
                  type="date"
                  value={g.fecha}
                  max={hoyLocalISO()}
                  onChange={(e) => cambiar(g.id, { fecha: e.target.value })}
                  disabled={bloqueado}
                />
                <Input label="Nota" value={g.nota} maxLength={300} onChange={(e) => cambiar(g.id, { nota: e.target.value })} disabled={bloqueado} />
              </div>

              <div className="flex flex-wrap items-center justify-between gap-2 text-xs" aria-live="polite">
                {g.estado === 'subiendo' && (
                  <div className="flex flex-1 items-center gap-2">
                    <progress className="h-2 flex-1" value={g.progreso} max={1} aria-label={`Avance del soporte ${i + 1}`} />
                    <span>{Math.round(g.progreso * 100)} %</span>
                  </div>
                )}
                {g.estado === 'listo' && <span className="font-medium text-emerald-700">Cargado. Queda en la cola de lectura.</span>}
                {g.estado === 'error' && (
                  <span className="flex items-center gap-2 text-rose-700">
                    {g.error}
                    <Button size="sm" variant="outline" leftIcon={<RotateCw className="h-3 w-3" aria-hidden="true" />} onClick={() => void subir(g)} disabled={subiendo}>
                      Reintentar
                    </Button>
                  </span>
                )}
                {g.estado === 'pendiente' && problema && <span className="text-amber-700">{problema}</span>}
              </div>
            </li>
          );
        })}
      </ol>

      <div className="flex items-center justify-between gap-2">
        <p className="text-xs text-texto-suave">
          {grupos.length === 0
            ? 'Todavía no ha agregado archivos.'
            : `${grupos.length} ${grupos.length === 1 ? 'soporte' : 'soportes'} · ${grupos.filter((g) => g.estado === 'listo').length} cargados`}
        </p>
        {terminados ? (
          <Button onClick={onCerrar}>Listo</Button>
        ) : (
          <Button
            leftIcon={<Upload className="h-4 w-4" aria-hidden="true" />}
            onClick={() => void subirTodos()}
            disabled={listos.length === 0 || subiendo}
            isLoading={subiendo}
          >
            {listos.length > 1 ? `Cargar ${listos.length} soportes` : 'Cargar soporte'}
          </Button>
        )}
      </div>
    </section>
  );
}
