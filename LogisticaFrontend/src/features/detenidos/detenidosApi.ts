import { apiClient } from '../../api/client';

export interface EdicionAjena {
  version: string;
  editorId: string;
  editor: string | null;
  editadoEn: string | null;
}

/**
 * Elemento de SharePoint detenido: lo editó alguien distinto de su dueño, o falló al guardarse con un
 * error que no se arregla reintentando (H24).
 */
export interface ElementoDetenido {
  lista: 'Viajes' | 'Soportes' | 'Reportes' | 'Perfiles';
  itemId: number;
  duenoId: string;
  dueno: string | null;
  detenidoEn: string;
  ediciones: EdicionAjena[];
  version: number;
  motivo: 'EdicionAjena' | 'ErrorPermanente';
  /** Con ErrorPermanente: el último error al guardarlo. */
  error: string | null;
}

export const listarDetenidos = () => apiClient<ElementoDetenido[]>('/api/sharepoint/detenidos');

export const liberarElemento = (lista: string, itemId: number, datos: { comentario: string; version: number }) =>
  apiClient<void>(`/api/sharepoint/detenidos/${lista}/${itemId}/liberar`, { method: 'POST', body: datos });
