import { useMutation } from '@tanstack/react-query';
import { FileJson, FileText, ShieldCheck } from 'lucide-react';
import { Alert } from '../../components/ui/Alert';
import { Button } from '../../components/ui/Button';
import { urlExpedienteJson, urlExpedientePdf, verificarExpediente } from './expedienteApi';

/** Expediente del viaje aprobado (fase 3): descargar PDF y JSON, y verificar su hash. */
export function ExpedienteViaje({ viajeId, expedientes, pendiente }: { viajeId: number; expedientes: number; pendiente: boolean }) {
  const verificar = useMutation({ mutationFn: () => verificarExpediente(viajeId) });

  if (expedientes === 0) {
    return pendiente ? (
      <Alert variant="info" title="Expediente pendiente">
        El viaje está aprobado y su expediente se está generando; si falló, se reintenta solo.
      </Alert>
    ) : null;
  }

  const r = verificar.data;
  return (
    <section className="tarjeta p-5 space-y-3" aria-label="Expediente del viaje">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-bold text-slate-900">Expediente{expedientes > 1 ? ` (n.º ${expedientes})` : ''}</h3>
        <div className="flex flex-wrap gap-2">
          <a
            href={urlExpedientePdf(viajeId)}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex min-h-[36px] items-center gap-1 rounded-control border border-slate-300 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 shadow-2xs transition hover:border-marca hover:bg-marca-suave hover:text-marca-fuerte"
          >
            <FileText className="h-4 w-4" aria-hidden="true" /> Descargar PDF
          </a>
          <a
            href={urlExpedienteJson(viajeId)}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex min-h-[36px] items-center gap-1 rounded-control border border-slate-300 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 shadow-2xs transition hover:border-marca hover:bg-marca-suave hover:text-marca-fuerte"
          >
            <FileJson className="h-4 w-4" aria-hidden="true" /> Descargar JSON
          </a>
          <Button size="sm" variant="outline" isLoading={verificar.isPending} onClick={() => verificar.mutate()}>
            <ShieldCheck className="h-4 w-4 mr-1" aria-hidden="true" /> Verificar
          </Button>
        </div>
      </div>
      {verificar.isError && <Alert variant="error">No se pudo verificar el expediente.</Alert>}
      {r &&
        (r.coincide && r.pdfCoincide ? (
          <Alert variant="success" title="El expediente verifica">
            El JSON y el PDF del expediente n.º {r.numero} coinciden con su SHA-256 guardado.
            <span className="block font-mono text-[11px] break-all mt-1">{r.sha256Guardado}</span>
          </Alert>
        ) : (
          <Alert variant="error" title="El expediente NO verifica">
            {!r.coincide && 'El JSON guardado no coincide con su SHA-256: fue modificado. '}
            {!r.pdfCoincide && 'El PDF del almacén no coincide con su SHA-256 o no está. '}
            <span className="block font-mono text-[11px] break-all mt-1">Guardado: {r.sha256Guardado}</span>
            <span className="block font-mono text-[11px] break-all">Calculado: {r.sha256Calculado}</span>
          </Alert>
        ))}
    </section>
  );
}
