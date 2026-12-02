import { API_BASE_URL, apiClient } from '../../api/client';

export interface VerificacionExpediente {
  viajeId: number;
  numero: number;
  sha256Guardado: string;
  sha256Calculado: string;
  coincide: boolean;
  sha256PdfGuardado: string;
  sha256PdfCalculado: string | null;
  pdfCoincide: boolean;
  generadoEn: string;
}

/** Enlaces del mismo origen: la cookie de sesión viaja sola y el backend responde con nosniff, inline y no-store. */
export const urlExpedientePdf = (viajeId: number) => `${API_BASE_URL}/api/viajes/${viajeId}/expediente.pdf`;
export const urlExpedienteJson = (viajeId: number) => `${API_BASE_URL}/api/viajes/${viajeId}/expediente.json`;

export const verificarExpediente = (viajeId: number) =>
  apiClient<VerificacionExpediente>(`/api/viajes/${viajeId}/expediente/verificar`);
