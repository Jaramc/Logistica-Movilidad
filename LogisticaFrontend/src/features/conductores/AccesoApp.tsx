import { useState } from 'react';
import { Copy, KeyRound } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { Pastilla, type Tono } from '../../components/ui/Estados';
import type { AccesoApp, AccesoCreado, Conductor, EstadoAccesoApp } from './conductoresApi';

const ESTADOS: Record<EstadoAccesoApp, { texto: string; tono: Tono }> = {
  SinAcceso: { texto: 'Sin acceso', tono: 'neutro' },
  Pendiente: { texto: 'Pendiente de primer ingreso', tono: 'ambar' },
  Activo: { texto: 'Activo', tono: 'verde' },
  Bloqueado: { texto: 'Bloqueado', tono: 'rojo' },
};

const fecha = (iso: string) =>
  new Date(iso).toLocaleDateString('es-CO', { day: 'numeric', month: 'short', year: 'numeric' });
const fechaYHora = (iso: string) =>
  new Date(iso).toLocaleString('es-CO', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' });

/** Columna "Acceso a la app": el estado y, debajo, el último ingreso o hasta cuándo sirve el código. */
export function EstadoAccesoApp({ acceso }: { acceso: AccesoApp | null | undefined }) {
  const estado = ESTADOS[acceso?.estado ?? 'SinAcceso'];
  return (
    <div className="space-y-0.5">
      <Pastilla tono={estado.tono}>{estado.texto}</Pastilla>
      {acceso?.estado === 'Pendiente' && acceso.codigoVenceEn && (
        <p className="text-xs text-texto-suave">El código vence el {fechaYHora(acceso.codigoVenceEn)}</p>
      )}
      {acceso?.estado !== 'Pendiente' && acceso?.ultimoIngreso && (
        <p className="text-xs text-texto-suave">Último ingreso: {fecha(acceso.ultimoIngreso)}</p>
      )}
    </div>
  );
}

/** El mensaje que la oficina le manda al conductor por WhatsApp (de tú, como la app). */
function mensajeWhatsApp(conductor: Conductor, acceso: AccesoCreado, origen: string) {
  const nombre = conductor.nombreCompleto.split(' ')[0] ?? '';
  const primero = nombre.charAt(0) + nombre.slice(1).toLowerCase();
  return [
    `Hola ${primero}. Este es tu acceso a la app de viajes:`,
    `${origen}/conductor/`,
    '',
    `Entra con tu cédula y este código: ${acceso.codigo}`,
    `Sirve una sola vez y vence el ${fechaYHora(acceso.venceEn)}. Al entrar, la app te pide crear tu clave.`,
    '',
    'En el celular puedes instalarla: en Android, menú > "Instalar app"; en iPhone, con Safari, Compartir > "Agregar a pantalla de inicio".',
  ].join('\n');
}

/**
 * Muestra el código temporal UNA sola vez, en grande, con botones para copiarlo o copiar el mensaje de WhatsApp.
 * Es un diálogo modal nativo: el foco queda adentro y Escape lo cierra.
 */
export function DialogoCodigoAcceso({ conductor, acceso, onCerrar }: { conductor: Conductor; acceso: AccesoCreado; onCerrar: () => void }) {
  const [copiado, setCopiado] = useState<'codigo' | 'mensaje' | 'error' | null>(null);
  const mensaje = mensajeWhatsApp(conductor, acceso, window.location.origin);

  const copiar = async (texto: string, que: 'codigo' | 'mensaje') => {
    try {
      await navigator.clipboard.writeText(texto);
      setCopiado(que);
    } catch {
      setCopiado('error'); // el navegador puede negar el permiso
    }
  };

  return (
    <dialog
      ref={(d) => {
        if (d && !d.open) {
          if (typeof d.showModal === 'function') d.showModal();
          else d.setAttribute('open', '');
        }
      }}
      onCancel={(e) => {
        e.preventDefault();
        onCerrar();
      }}
      aria-labelledby="titulo-codigo-acceso"
      className="m-auto w-[min(32rem,calc(100vw-2rem))] rounded-xl border border-borde bg-superficie p-0 shadow-2xl backdrop:bg-slate-900/40"
    >
      <div className="space-y-4 p-5">
        <h3 id="titulo-codigo-acceso" className="flex items-center gap-2 font-bold text-slate-900">
          <KeyRound className="h-5 w-5" aria-hidden="true" />
          {acceso.restablecido ? 'Acceso restablecido' : 'Acceso creado'}: {conductor.nombreCompleto}
        </h3>
        <p className="text-sm text-slate-700">
          El conductor entra en <span className="font-mono">/conductor/</span> con su cédula{' '}
          <span className="font-mono">{acceso.cedula}</span> y este código:
        </p>
        <p
          className="select-all rounded-lg border border-slate-200 bg-slate-50 py-4 text-center font-mono text-4xl font-bold tracking-[0.3em] text-slate-900"
          aria-label="Código temporal"
          data-testid="codigo-acceso"
        >
          {acceso.codigo}
        </p>
        <Alert variant="warning" title="No se volverá a mostrar">
          Cópielo ahora y mándeselo al conductor. Sirve una sola vez y vence el {fechaYHora(acceso.venceEn)}. Si se
          pierde, use "Restablecer acceso".
          {acceso.restablecido && ' Las sesiones abiertas del conductor se cerraron.'}
        </Alert>
        <div>
          <p className="mb-1 text-xs font-semibold uppercase text-texto-suave">Mensaje para WhatsApp</p>
          <pre className="whitespace-pre-wrap rounded-lg border border-slate-200 bg-slate-50 p-3 font-sans text-sm text-slate-800" data-testid="mensaje-whatsapp">
            {mensaje}
          </pre>
        </div>
        <p role="status" className="text-sm text-slate-700">
          {copiado === 'codigo' && 'Código copiado.'}
          {copiado === 'mensaje' && 'Mensaje copiado: péguelo en el chat de WhatsApp del conductor.'}
          {copiado === 'error' && 'No se pudo copiar: selecciónelo a mano.'}
        </p>
        <div className="flex flex-wrap justify-end gap-2">
          <Button variant="outline" onClick={() => void copiar(acceso.codigo, 'codigo')}>
            <Copy className="h-4 w-4" aria-hidden="true" /> Copiar código
          </Button>
          <Button variant="outline" onClick={() => void copiar(mensaje, 'mensaje')}>
            <Copy className="h-4 w-4" aria-hidden="true" /> Copiar mensaje
          </Button>
          <Button onClick={onCerrar}>Listo, ya lo copié</Button>
        </div>
      </div>
    </dialog>
  );
}
