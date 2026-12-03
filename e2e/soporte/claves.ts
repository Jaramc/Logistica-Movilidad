import { randomBytes } from 'node:crypto';

/**
 * Contraseña inventada, distinta en cada corrida. Las pruebas no llevan contraseñas escritas, ni siquiera
 * falsas: gitleaks las detecta y revisa todo el historial (.gitleaksignore).
 */
export const claveAlAzar = (): string => `Prueba ${randomBytes(12).toString('base64url')}`;
