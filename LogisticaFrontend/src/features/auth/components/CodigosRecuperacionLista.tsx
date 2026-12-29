import { useState } from 'react';
import { Button } from '../../../components/ui/Button';
import { Alert } from '../../../components/ui/Alert';

/** Muestra los códigos UNA sola vez. Se pueden copiar o descargar como texto; nunca se guardan en el navegador. */
export function CodigosRecuperacionLista({ codigos, continuando, onContinuar }: { codigos: string[]; continuando?: boolean; onContinuar: () => void }) {
  const descargar = () => {
    const contenido = ['Códigos de recuperación — Logística & Movilidad', 'Cada código sirve una sola vez.', '', ...codigos].join('\n');
    const url = URL.createObjectURL(new Blob([contenido], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = 'codigos-recuperacion.txt';
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };

  const [copiado, setCopiado] = useState<'si' | 'no' | null>(null);
  const copiar = async () => {
    try {
      await navigator.clipboard.writeText(codigos.join('\n'));
      setCopiado('si');
    } catch {
      setCopiado('no'); // el navegador puede negar el permiso
    }
  };

  return (
    <div className="space-y-4">
      <Alert variant="warning" title="Guárdelos ahora">
        Estos códigos se muestran una sola vez. Úselos si pierde el teléfono; cada uno sirve una vez.
      </Alert>
      <ul className="grid grid-cols-2 gap-2 font-mono text-sm bg-slate-50 border border-slate-200 rounded-lg p-4" aria-label="Códigos de recuperación">
        {codigos.map((c) => (
          <li key={c} className="text-slate-800">
            {c}
          </li>
        ))}
      </ul>
      <p role="status" className="text-sm text-slate-700">
        {copiado === 'si' && 'Códigos copiados. Péguelos en un lugar seguro.'}
        {copiado === 'no' && 'No se pudieron copiar: selecciónelos a mano o descárguelos.'}
      </p>
      <div className="flex gap-2">
        <Button variant="outline" onClick={() => void copiar()} className="flex-1">
          Copiar
        </Button>
        <Button variant="outline" onClick={descargar} className="flex-1">
          Descargar .txt
        </Button>
        <Button onClick={onContinuar} isLoading={continuando} className="flex-1">
          Ya los guardé
        </Button>
      </div>
    </div>
  );
}
