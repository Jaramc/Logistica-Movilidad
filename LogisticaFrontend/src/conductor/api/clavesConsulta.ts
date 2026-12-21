/** Claves de react-query de la app del conductor (todas bajo 'conductor', para refrescarlas juntas). */
export const claves = {
  perfil: ['conductor', 'perfil'] as const,
  viajes: ['conductor', 'viajes'] as const,
  viaje: (id: number) => ['conductor', 'viaje', id] as const,
  vehiculos: ['conductor', 'vehiculos'] as const,
  reportes: ['conductor', 'reportes'] as const,
};
