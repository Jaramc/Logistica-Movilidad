import { apiClient } from '../../api/client';

export interface EdicionAjena {
  version: string;
  editorId: string;
  editor: string | null;
  editadoEn: string | null;
}

/** Elemento de SharePoint que no se procesa porque lo editó alguien distinto de su dueño. */
export interface ElementoDetenido {
  lista: 'Viajes' | 'Soportes' | 'Reportes' | 'Perfiles';
  itemId: number;
  duenoId: string;
  dueno: string | null;
  detenidoEn: string;
  ediciones: EdicionAjena[];
  version: number;
}

export const listarDetenidos = () => apiClient<ElementoDetenido[]>('/api/sharepoint/detenidos');

export const liberarElemento = (lista: string, itemId: number, datos: { comentario: string; version: number }) =>
  apiClient<void>(`/api/sharepoint/detenidos/${lista}/${itemId}/liberar`, { method: 'POST', body: datos });
