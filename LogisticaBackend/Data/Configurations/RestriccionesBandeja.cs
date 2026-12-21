namespace LogisticaBackend.Data.Configurations;

/// <summary>Nombres de las restricciones de la bandeja de soportes (fase 2), para reconocerlas en las excepciones.</summary>
public static class RestriccionesBandeja
{
    public const string SoporteSpItemIdUnico = "ux_soportes_sp_item_id";
    public const string SoporteOrigenCoherente = "ck_soportes_origen_coherente";
    public const string SoporteBorradoRechazado = "ck_soportes_borrado_rechazado";
    public const string SoporteValoresNoNegativos = "ck_soportes_valores_no_negativos";
    public const string SoporteAceptadoConValor = "ck_soportes_aceptado_con_valor";
    public const string SoporteRechazadoConMotivo = "ck_soportes_rechazado_con_motivo";
    public const string SoporteConfianzaEnRango = "ck_soportes_confianza_en_rango";

    public const string ArchivoUnDueno = "ck_soporte_archivos_un_dueno";
    public const string ArchivoTamanoPositivo = "ck_soporte_archivos_tamano_positivo";
    public const string ArchivoSha256Formato = "ck_soporte_archivos_sha256_formato";
    public const string ArchivoSoporteHashUnico = "ux_soporte_archivos_soporte_sha256";
    public const string ArchivoViajeHashUnico = "ux_soporte_archivos_viaje_sha256";

    public const string ReporteSpItemIdUnico = "ux_reportes_conductor_sp_item_id";
    public const string ReporteAtendidoConRespuesta = "ck_reportes_conductor_atendido_con_respuesta";

    public const string PerfilConductorUnico = "ux_perfiles_sharepoint_conductor_id";
    public const string PerfilSpItemIdUnico = "ux_perfiles_sharepoint_sp_item_id";

}
