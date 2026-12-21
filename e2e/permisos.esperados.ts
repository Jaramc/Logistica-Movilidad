/**
 * Bloque 5: quién puede llamar cada endpoint de la API. La matriz (pruebas/ataque/permisos.spec.ts)
 * recorre el OpenAPI del backend y compara con esta tabla: un endpoint nuevo que no esté aquí, o uno
 * de aquí que ya no exista, hace fallar la prueba.
 *
 * - publico: sin sesión (el inicio de sesión).
 * - sesion: cualquier sesión, de cualquier rol.
 * - lectura: Consulta, Revisor y Administrador (política PuedeLeer).
 * - revision: Revisor y Administrador (PuedeRevisar).
 * - admin: solo Administrador (SoloAdministrador).
 * - propio: solo el dueño del recurso. La matriz usa el id de otra persona: 403 para todos los roles.
 * - conductor: solo la sesión de un conductor en su app web. Ninguna sesión del panel la cumple: el panel
 *   ni siquiera se lee en esas rutas, así que cualquier rol del panel recibe 401, como sin sesión.
 *
 * Decidido con la dueña del proyecto: pagos y descuentos, y crear, editar, saldo inicial y desactivar
 * conductores y vehículos, son solo del Administrador (docs/e2e-hallazgos.md).
 * Las reglas que dependen de los datos (una alerta roja solo la acepta un Administrador, aprobar en
 * rojo, etc.) no son de esta tabla: se prueban aparte con datos reales.
 */
export type Acceso = 'publico' | 'sesion' | 'lectura' | 'revision' | 'admin' | 'propio' | 'conductor';

export const PERMISOS_ESPERADOS: Record<string, Acceso> = {
  // Autenticación
  'GET /api/auth/antiforgery': 'publico',
  'POST /api/auth/login': 'publico',
  'POST /api/auth/login-2fa': 'publico',
  'POST /api/auth/login-recuperacion': 'publico',
  'GET /api/auth/me': 'sesion',
  'POST /api/auth/logout': 'sesion',
  'POST /api/auth/olvidar-equipo': 'sesion',
  'POST /api/auth/cambiar-password': 'sesion',
  'POST /api/auth/2fa/configurar': 'sesion',
  'POST /api/auth/2fa/verificar': 'sesion',
  'POST /api/auth/2fa/regenerar-codigos': 'sesion',

  // App web de los conductores (su propia cookie y sus propias políticas)
  'GET /api/conductor/auth/antiforgery': 'publico',
  'POST /api/conductor/auth/ingresar': 'publico',
  'GET /api/conductor/auth/sesion': 'conductor',
  'POST /api/conductor/auth/cambiar-clave': 'conductor',
  'POST /api/conductor/auth/salir': 'conductor',
  'GET /api/conductor/auth/consentimiento': 'conductor',
  'POST /api/conductor/auth/consentimiento': 'conductor',
  'GET /api/conductor/perfil': 'conductor',
  'GET /api/conductor/vehiculos': 'conductor',
  'GET /api/conductor/viajes': 'conductor',
  'POST /api/conductor/viajes': 'conductor',
  'GET /api/conductor/viajes/{id}': 'conductor',
  'POST /api/conductor/viajes/{id}/soportes': 'conductor',
  'POST /api/conductor/viajes/{id}/cerrar': 'conductor',
  'GET /api/conductor/viajes/{id}/liquidacion.pdf': 'conductor',
  'GET /api/conductor/reportes': 'conductor',
  'POST /api/conductor/reportes': 'conductor',

  // Viajes
  'GET /api/viajes': 'lectura',
  'POST /api/viajes': 'revision',
  'GET /api/viajes/{id}': 'lectura',
  'POST /api/viajes/{id}/traslados': 'revision',
  'POST /api/viajes/{id}/aprobar': 'revision',
  'POST /api/viajes/{id}/reabrir': 'admin',
  'POST /api/viajes/{id}/liquidar-con-soportes': 'revision',
  'GET /api/viajes/{id}/conciliacion': 'lectura',
  'POST /api/viajes/{id}/justificaciones': 'revision',
  'POST /api/viajes/{id}/justificaciones/{justificacionId}/anular': 'revision',
  'GET /api/viajes/{id}/alertas': 'lectura',
  'POST /api/viajes/{id}/alertas/{alertaId}/decidir': 'revision',
  'GET /api/viajes/{id}/expediente.pdf': 'lectura',
  'GET /api/viajes/{id}/expediente.json': 'lectura',
  'GET /api/viajes/{id}/expediente/verificar': 'lectura',

  // Soportes y archivos
  'GET /api/viajes/{viajeId}/soportes': 'lectura',
  'GET /api/soportes/{id}/archivos/{archivoId}': 'lectura',
  'GET /api/viajes/{viajeId}/archivos/{archivoId}': 'lectura',
  'POST /api/soportes/{id}/aceptar': 'revision',
  'POST /api/soportes/{id}/rechazar': 'revision',
  // Carga desde la oficina. Corregir y borrar: además, solo quien lo cargó o un Administrador (se prueba con datos).
  'POST /api/viajes/{viajeId}/soportes': 'revision',
  'PUT /api/soportes/{id}/carga': 'revision',
  'POST /api/soportes/{id}/borrar': 'revision',

  // Planillas
  'POST /api/Planillas/extraer': 'revision',
  'POST /api/Planillas': 'revision',
  'GET /api/Planillas': 'lectura',
  'GET /api/Planillas/{id}': 'lectura',
  'GET /api/Planillas/conceptos': 'lectura',
  'GET /api/Planillas/descargar-consolidado': 'admin',

  // Conductores y cuenta corriente
  'GET /api/conductores': 'lectura',
  'POST /api/conductores': 'admin',
  'GET /api/conductores/{id}': 'lectura',
  'PUT /api/conductores/{id}': 'admin',
  'PUT /api/conductores/{id}/cuenta-microsoft': 'admin',
  'POST /api/conductores/{id}/desactivar': 'admin',
  'POST /api/conductores/{id}/acceso': 'admin',
  'DELETE /api/conductores/{id}/acceso': 'admin',
  'POST /api/conductores/{id}/saldo-inicial': 'admin',
  'GET /api/conductores/{id}/movimientos': 'lectura',
  'POST /api/conductores/{id}/pagos': 'admin',
  'POST /api/conductores/{id}/ajustes': 'admin',

  // Vehículos
  'GET /api/vehiculos': 'lectura',
  'POST /api/vehiculos': 'admin',
  'POST /api/vehiculos/{id}/desactivar': 'admin',

  // Reportes de los conductores y SharePoint
  'GET /api/reportes-conductores': 'lectura',
  'POST /api/reportes-conductores/{id}/responder': 'revision',
  'GET /api/sharepoint/estado': 'admin',
  'GET /api/sharepoint/detenidos': 'admin',
  'POST /api/sharepoint/detenidos/{lista}/{itemId}/liberar': 'admin',

  // Usuarios y auditoría
  'GET /api/usuarios': 'admin',
  'POST /api/usuarios': 'admin',
  'PUT /api/usuarios/{id}/rol': 'admin',
  'PUT /api/usuarios/{id}/estado': 'admin',
  'POST /api/usuarios/{id}/password-temporal': 'admin',
  'POST /api/usuarios/{id}/reiniciar-2fa': 'admin',
  'GET /api/usuarios/{id}/sesiones': 'admin',
  'GET /api/usuarios/{id}/foto': 'lectura',
  'PUT /api/usuarios/{id}/foto': 'propio',
  'DELETE /api/usuarios/{id}/foto': 'admin', // y cada quien la suya (foto-perfil.spec.ts)
  'POST /api/usuarios/{id}/sesiones/cerrar': 'admin',
  'POST /api/usuarios/{id}/sesiones/{sesionId}/cerrar': 'admin',
  'GET /api/auditoria': 'admin',

  // Movi, el asistente: consulta con los permisos de cada quien; las acciones las confirma la persona.
  'GET /api/movi/estado': 'lectura',
  'POST /api/movi/mensajes': 'lectura',
};
