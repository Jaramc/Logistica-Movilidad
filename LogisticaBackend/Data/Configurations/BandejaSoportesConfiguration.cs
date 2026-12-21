using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Data.Configurations;

public class SoporteConfiguration : IEntityTypeConfiguration<Soporte>
{
    public void Configure(EntityTypeBuilder<Soporte> builder)
    {
        builder.ToTable("soportes", t =>
        {
            t.HasCheckConstraint(RestriccionesBandeja.SoporteValoresNoNegativos,
                "valor_conductor >= 0 AND (valor_leido IS NULL OR valor_leido >= 0) AND (valor_aceptado IS NULL OR valor_aceptado >= 0)");
            t.HasCheckConstraint(RestriccionesBandeja.SoporteAceptadoConValor, "estado <> 'Aceptado' OR valor_aceptado IS NOT NULL");
            t.HasCheckConstraint(RestriccionesBandeja.SoporteRechazadoConMotivo, "estado <> 'Rechazado' OR motivo_rechazo IS NOT NULL");
            // Uno del conductor viene de SharePoint (con elemento) o de la app web (sin él); uno de la oficina trae
            // canal, quién y cuándo, y no tiene elemento.
            t.HasCheckConstraint(RestriccionesBandeja.SoporteOrigenCoherente,
                "(origen = 'AppConductor' AND canal_recepcion IS NULL AND cargado_por_usuario_id IS NULL) " +
                "OR (origen = 'CargadoPorOficina' AND sp_item_id IS NULL AND canal_recepcion IS NOT NULL AND cargado_por_usuario_id IS NOT NULL AND cargado_en IS NOT NULL)");
            t.HasCheckConstraint(RestriccionesBandeja.SoporteBorradoRechazado, "borrado_en IS NULL OR (estado = 'Rechazado' AND origen = 'CargadoPorOficina')");
            t.HasCheckConstraint(RestriccionesBandeja.SoporteConfianzaEnRango,
                "confianza_lectura IS NULL OR (confianza_lectura >= 0 AND confianza_lectura <= 1)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(x => x.ViajeId).HasColumnName("viaje_id").IsRequired();
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.Origen).HasColumnName("origen").HasConversion<string>().HasMaxLength(20)
            .HasDefaultValue(OrigenSoporte.AppConductor).HasSentinel(OrigenSoporte.AppConductor).IsRequired();
        builder.Property(x => x.CanalRecepcion).HasColumnName("canal_recepcion").HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CargadoPorUsuarioId).HasColumnName("cargado_por_usuario_id");
        builder.Property(x => x.CargadoEn).HasColumnName("cargado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.NotaCarga).HasColumnName("nota_carga").HasMaxLength(300);
        builder.Property(x => x.FechaAproximada).HasColumnName("fecha_aproximada").HasColumnType("date");
        builder.Property(x => x.BorradoEn).HasColumnName("borrado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.BorradoPorUsuarioId).HasColumnName("borrado_por_usuario_id");
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.CargadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.BorradoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Tipo).HasColumnName("tipo").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ValorConductor).HasColumnName("valor_conductor").HasPrecision(14, 2).IsRequired();
        builder.Property(x => x.CategoriaConductor).HasColumnName("categoria_conductor").HasMaxLength(60);
        builder.Property(x => x.CategoriaCorregida).HasColumnName("categoria_corregida").HasMaxLength(20);
        builder.Property(x => x.Nota).HasColumnName("nota").HasMaxLength(500);
        builder.Property(x => x.NombreVendedor).HasColumnName("nombre_vendedor").HasMaxLength(150);
        builder.Property(x => x.DocumentoVendedor).HasColumnName("documento_vendedor").HasMaxLength(30);
        builder.Property(x => x.CelularVendedor).HasColumnName("celular_vendedor").HasMaxLength(20);
        builder.Property(x => x.CapturadoEn).HasColumnName("capturado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.RecibidoEn).HasColumnName("recibido_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.Estado).HasColumnName("estado").HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.Property(x => x.ValorLeido).HasColumnName("valor_leido").HasPrecision(14, 2);
        builder.Property(x => x.NitProveedor).HasColumnName("nit_proveedor").HasMaxLength(15);
        builder.Property(x => x.DvProveedor).HasColumnName("dv_proveedor").HasMaxLength(1);
        builder.Property(x => x.NombreProveedor).HasColumnName("nombre_proveedor").HasMaxLength(200);
        builder.Property(x => x.Cufe).HasColumnName("cufe").HasMaxLength(120);
        builder.Property(x => x.FuenteLectura).HasColumnName("fuente_lectura").HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.ConfianzaLectura).HasColumnName("confianza_lectura").HasPrecision(5, 4);
        builder.Property(x => x.FechaFactura).HasColumnName("fecha_factura").HasColumnType("date");
        builder.Property(x => x.NumeroFactura).HasColumnName("numero_factura").HasMaxLength(50);
        builder.Property(x => x.NitComprador).HasColumnName("nit_comprador").HasMaxLength(20);
        builder.Property(x => x.ValorImpreso).HasColumnName("valor_impreso").HasPrecision(14, 2);
        builder.Property(x => x.NitImpreso).HasColumnName("nit_impreso").HasMaxLength(15);
        builder.Property(x => x.FechaImpresa).HasColumnName("fecha_impresa").HasColumnType("date");
        builder.Property(x => x.QrSinComparar).HasColumnName("qr_sin_comparar").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.IntentosLectura).HasColumnName("intentos_lectura").HasDefaultValue(0).IsRequired();

        builder.Property(x => x.ValorAceptado).HasColumnName("valor_aceptado").HasPrecision(14, 2);
        builder.Property(x => x.MotivoRechazo).HasColumnName("motivo_rechazo").HasMaxLength(300);
        builder.Property(x => x.JustificacionAceptacion).HasColumnName("justificacion_aceptacion").HasMaxLength(300);
        builder.Property(x => x.AceptadoPorUsuarioId).HasColumnName("aceptado_por_usuario_id");
        builder.Property(x => x.AceptadoEn).HasColumnName("aceptado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.RechazadoPorUsuarioId).HasColumnName("rechazado_por_usuario_id");
        builder.Property(x => x.RechazadoEn).HasColumnName("rechazado_en").HasColumnType("timestamp with time zone");
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.AceptadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.RechazadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.EditadoDespuesDeEnviar).HasColumnName("editado_despues_de_enviar").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.EditadoTrasAprobacion).HasColumnName("editado_tras_aprobacion").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.SnapshotOriginal).HasColumnName("snapshot_original").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.HuellaApp).HasColumnName("huella_app").HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.UltimaModificacionVista).HasColumnName("ultima_modificacion_vista").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Version).IsRowVersion();

        builder.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.SpItemId).IsUnique().HasDatabaseName(RestriccionesBandeja.SoporteSpItemIdUnico)
            .HasFilter("sp_item_id IS NOT NULL");
        builder.HasIndex(x => x.ViajeId).HasDatabaseName("ix_soportes_viaje_id");
        // El lector toma los pendientes con menos intentos primero.
        builder.HasIndex(x => new { x.IntentosLectura, x.Id }).HasDatabaseName("ix_soportes_pendientes_lectura").HasFilter("estado = 'Recibido'");
        builder.HasIndex(x => x.Cufe).HasDatabaseName("ix_soportes_cufe").HasFilter("cufe IS NOT NULL");
    }
}


public class SoporteArchivoConfiguration : IEntityTypeConfiguration<SoporteArchivo>
{
    public void Configure(EntityTypeBuilder<SoporteArchivo> builder)
    {
        builder.ToTable("soporte_archivos", t =>
        {
            t.HasCheckConstraint(RestriccionesBandeja.ArchivoUnDueno, "num_nonnulls(soporte_id, viaje_id) = 1");
            t.HasCheckConstraint(RestriccionesBandeja.ArchivoTamanoPositivo, "tamano_bytes > 0");
            t.HasCheckConstraint(RestriccionesBandeja.ArchivoSha256Formato, "sha256 ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(x => x.SoporteId).HasColumnName("soporte_id");
        builder.Property(x => x.ViajeId).HasColumnName("viaje_id");
        builder.Property(x => x.NombreArchivo).HasColumnName("nombre_archivo").HasMaxLength(255).IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(50).IsRequired();
        builder.Property(x => x.TamanoBytes).HasColumnName("tamano_bytes").IsRequired();
        builder.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.PHash).HasColumnName("phash");
        builder.Property(x => x.RutaAlmacen).HasColumnName("ruta_almacen").HasMaxLength(300).IsRequired();
        builder.Property(x => x.RecibidoEn).HasColumnName("recibido_en").HasColumnType("timestamp with time zone").IsRequired();

        builder.HasOne(x => x.Soporte).WithMany(s => s.Archivos).HasForeignKey(x => x.SoporteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.Sha256).HasDatabaseName("ix_soporte_archivos_sha256");
        // El mismo archivo no se registra dos veces para el mismo dueño: la ingesta es idempotente.
        builder.HasIndex(x => new { x.SoporteId, x.Sha256 }).IsUnique()
            .HasDatabaseName(RestriccionesBandeja.ArchivoSoporteHashUnico).HasFilter("soporte_id IS NOT NULL");
        builder.HasIndex(x => new { x.ViajeId, x.Sha256 }).IsUnique()
            .HasDatabaseName(RestriccionesBandeja.ArchivoViajeHashUnico).HasFilter("viaje_id IS NOT NULL");
    }
}

public class ReporteConductorConfiguration : IEntityTypeConfiguration<ReporteConductor>
{
    public void Configure(EntityTypeBuilder<ReporteConductor> builder)
    {
        builder.ToTable("reportes_conductor", t =>
        {
            t.HasCheckConstraint(RestriccionesBandeja.ReporteAtendidoConRespuesta,
                "estado <> 'Atendido' OR (respuesta IS NOT NULL AND atendido_en IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(x => x.ConductorId).HasColumnName("conductor_id").IsRequired();
        builder.Property(x => x.ViajeId).HasColumnName("viaje_id");
        // Null: lo envió el conductor desde la app web.
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.Tipo).HasColumnName("tipo").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Valor).HasColumnName("valor").HasPrecision(14, 2);
        builder.Property(x => x.Fecha).HasColumnName("fecha").HasColumnType("date");
        builder.Property(x => x.Nota).HasColumnName("nota").HasMaxLength(500);
        builder.Property(x => x.Estado).HasColumnName("estado").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Respuesta).HasColumnName("respuesta").HasMaxLength(500);
        builder.Property(x => x.AtendidoPorUsuarioId).HasColumnName("atendido_por_usuario_id");
        builder.Property(x => x.AtendidoEn).HasColumnName("atendido_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreadoEn).HasColumnName("creado_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.Version).IsRowVersion();

        builder.HasOne(x => x.Conductor).WithMany().HasForeignKey(x => x.ConductorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.AtendidoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.SpItemId).IsUnique().HasDatabaseName(RestriccionesBandeja.ReporteSpItemIdUnico)
            .HasFilter("sp_item_id IS NOT NULL");
        builder.HasIndex(x => x.ConductorId).HasDatabaseName("ix_reportes_conductor_conductor_id");
        builder.HasIndex(x => x.Estado).HasDatabaseName("ix_reportes_conductor_pendientes").HasFilter("estado = 'Pendiente'");
    }
}

public class PerfilSharePointConfiguration : IEntityTypeConfiguration<PerfilSharePoint>
{
    public void Configure(EntityTypeBuilder<PerfilSharePoint> builder)
    {
        builder.ToTable("perfiles_sharepoint");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.ConductorId).HasColumnName("conductor_id").IsRequired();
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id").IsRequired();

        builder.HasOne(x => x.Conductor).WithMany().HasForeignKey(x => x.ConductorId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ConductorId).IsUnique().HasDatabaseName(RestriccionesBandeja.PerfilConductorUnico);
        builder.HasIndex(x => x.SpItemId).IsUnique().HasDatabaseName(RestriccionesBandeja.PerfilSpItemIdUnico);
    }
}

public class PublicacionElementoConfiguration : IEntityTypeConfiguration<PublicacionElemento>
{
    public void Configure(EntityTypeBuilder<PublicacionElemento> builder)
    {
        builder.ToTable("publicaciones_elementos");
        builder.HasKey(x => new { x.Lista, x.SpItemId });
        builder.Property(x => x.Lista).HasColumnName("lista").HasMaxLength(30);
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.Hash).HasColumnName("hash").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.Campos).HasColumnName("campos").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ActualizadoEn).HasColumnName("actualizado_en").HasColumnType("timestamp with time zone").IsRequired();
    }
}

public class SyncEstadoConfiguration : IEntityTypeConfiguration<SyncEstado>
{
    public void Configure(EntityTypeBuilder<SyncEstado> builder)
    {
        builder.ToTable("sync_estado");
        builder.HasKey(x => x.Lista);
        builder.Property(x => x.Lista).HasColumnName("lista").HasMaxLength(30);
        builder.Property(x => x.DeltaLink).HasColumnName("delta_link");
        builder.Property(x => x.UltimaEjecucion).HasColumnName("ultima_ejecucion").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UltimoError).HasColumnName("ultimo_error").HasMaxLength(2000);
    }
}

public class VersionSharePointProcesadaConfiguration : IEntityTypeConfiguration<VersionSharePointProcesada>
{
    public void Configure(EntityTypeBuilder<VersionSharePointProcesada> builder)
    {
        builder.ToTable("versiones_sharepoint_procesadas");
        builder.HasKey(x => new { x.Lista, x.SpItemId });
        builder.Property(x => x.Lista).HasColumnName("lista").HasMaxLength(30);
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.UltimaVersion).HasColumnName("ultima_version").HasPrecision(10, 1);
        builder.Property(x => x.ActualizadoEn).HasColumnName("actualizado_en").HasColumnType("timestamp with time zone");
    }
}

public class FalloTransitorioSharePointConfiguration : IEntityTypeConfiguration<FalloTransitorioSharePoint>
{
    public const string Tabla = "fallos_transitorios_sharepoint";

    public void Configure(EntityTypeBuilder<FalloTransitorioSharePoint> builder)
    {
        builder.ToTable(Tabla);
        builder.HasKey(x => new { x.Lista, x.SpItemId });
        builder.Property(x => x.Lista).HasColumnName("lista").HasMaxLength(30);
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.Consecutivos).HasColumnName("consecutivos").IsRequired();
        builder.Property(x => x.UltimoError).HasColumnName("ultimo_error").HasMaxLength(2000).IsRequired();
        builder.Property(x => x.ActualizadoEn).HasColumnName("actualizado_en").HasColumnType("timestamp with time zone").IsRequired();
    }
}

public class ElementoDetenidoSharePointConfiguration : IEntityTypeConfiguration<ElementoDetenidoSharePoint>
{
    public void Configure(EntityTypeBuilder<ElementoDetenidoSharePoint> builder)
    {
        builder.ToTable("elementos_detenidos_sharepoint");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Lista).HasColumnName("lista").HasMaxLength(30);
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.Motivo).HasColumnName("motivo").HasConversion<string>().HasMaxLength(20)
            .IsRequired();
        builder.Property(x => x.Error).HasColumnName("error").HasMaxLength(2000);
        builder.Property(x => x.CreadoPor).HasColumnName("creado_por");
        builder.Property(x => x.Ediciones).HasColumnName("ediciones").HasColumnType("jsonb");
        builder.Property(x => x.UltimaVersionAjena).HasColumnName("ultima_version_ajena").HasPrecision(10, 1);
        builder.Property(x => x.DetenidoEn).HasColumnName("detenido_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.LiberadoEn).HasColumnName("liberado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.LiberadoPorUsuarioId).HasColumnName("liberado_por_usuario_id");
        builder.Property(x => x.ComentarioLiberacion).HasColumnName("comentario_liberacion").HasMaxLength(500);
        builder.Property(x => x.ProcesadoEn).HasColumnName("procesado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Version).IsRowVersion();
        // Un elemento solo puede estar detenido una vez a la vez; las liberaciones anteriores quedan.
        builder.HasIndex(x => new { x.Lista, x.SpItemId }).IsUnique().HasFilter("liberado_en IS NULL").HasDatabaseName("ux_elementos_detenidos_vigentes");
    }
}

public class PublicacionPendienteConfiguration : IEntityTypeConfiguration<PublicacionPendiente>
{
    public void Configure(EntityTypeBuilder<PublicacionPendiente> builder)
    {
        builder.ToTable("publicaciones_pendientes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.ConductorId).HasColumnName("conductor_id").IsRequired();
        builder.Property(x => x.Motivo).HasColumnName("motivo").HasMaxLength(100).IsRequired();
        builder.Property(x => x.CreadoEn).HasColumnName("creado_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.PublicadoEn).HasColumnName("publicado_en").HasColumnType("timestamp with time zone");

        builder.HasOne(x => x.Conductor).WithMany().HasForeignKey(x => x.ConductorId).OnDelete(DeleteBehavior.Restrict);

        // El worker solo busca las que faltan por publicar.
        builder.HasIndex(x => x.ConductorId).HasDatabaseName("ix_publicaciones_pendientes_sin_publicar").HasFilter("publicado_en IS NULL");
    }
}
