using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Data.Configurations;

public class ViajeConfiguration : IEntityTypeConfiguration<Viaje>
{
    public void Configure(EntityTypeBuilder<Viaje> builder)
    {
        builder.ToTable("viajes", t =>
        {
            t.HasCheckConstraint(RestriccionesCatalogos.FechasEnOrden, "fecha_fin IS NULL OR fecha_fin >= fecha_inicio");
            t.HasCheckConstraint(RestriccionesCatalogos.AnticipoDeclaradoNoNegativo, "anticipo_declarado IS NULL OR anticipo_declarado >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(x => x.ConductorId).HasColumnName("conductor_id").IsRequired();
        builder.Property(x => x.VehiculoId).HasColumnName("vehiculo_id").IsRequired();

        builder.Property(x => x.Origen).HasColumnName("origen").HasMaxLength(100).IsRequired();
        builder.Property(x => x.Destino).HasColumnName("destino").HasMaxLength(100).IsRequired();
        builder.Property(x => x.Cliente).HasColumnName("cliente").HasMaxLength(150).IsRequired();
        builder.Property(x => x.Manifiesto).HasColumnName("manifiesto").HasMaxLength(50);

        builder.Property(x => x.Flete).HasColumnName("flete").HasPrecision(14, 2).HasDefaultValue(0m).IsRequired();
        builder.Property(x => x.AnticipoDeclarado).HasColumnName("anticipo_declarado").HasPrecision(14, 2);
        builder.Property(x => x.SpItemId).HasColumnName("sp_item_id");
        builder.Property(x => x.CanalCreacion).HasColumnName("canal_creacion").HasConversion<string>().HasMaxLength(20)
            .HasDefaultValue(CanalCreacionViaje.Panel).HasSentinel(CanalCreacionViaje.Panel).IsRequired();

        builder.Property(x => x.FechaInicio).HasColumnName("fecha_inicio").HasColumnType("date").IsRequired();
        builder.Property(x => x.FechaFin).HasColumnName("fecha_fin").HasColumnType("date");

        builder.Property(x => x.Estado).HasColumnName("estado").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ModoLiquidacion).HasColumnName("modo_liquidacion").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Semaforo).HasColumnName("semaforo").HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.JustificacionAprobacion).HasColumnName("justificacion_aprobacion").HasMaxLength(500);
        builder.Property(x => x.ExpedientePendiente).HasColumnName("expediente_pendiente").HasDefaultValue(false).IsRequired();

        builder.Property(x => x.SaldoViaje).HasColumnName("saldo_viaje").HasPrecision(14, 2);

        builder.Property(x => x.CreadoPorUsuarioId).HasColumnName("creado_por_usuario_id");
        builder.Property(x => x.AprobadoPorUsuarioId).HasColumnName("aprobado_por_usuario_id");
        builder.Property(x => x.AprobadoEn).HasColumnName("aprobado_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.SaldadoEn).HasColumnName("saldado_en").HasColumnType("timestamp with time zone");

        builder.Property(x => x.ActualizadoEn).HasColumnName("actualizado_en").HasColumnType("timestamp with time zone");

        builder.Property(x => x.Version).IsRowVersion();

        builder.HasOne(x => x.Conductor).WithMany().HasForeignKey(x => x.ConductorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Vehiculo).WithMany().HasForeignKey(x => x.VehiculoId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Domain.Entities.Usuario>().WithMany().HasForeignKey(x => x.CreadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Domain.Entities.Usuario>().WithMany().HasForeignKey(x => x.AprobadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Traslados).WithOne(t => t.Viaje).HasForeignKey(t => t.ViajeId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.Semaforo).HasDatabaseName("ix_viajes_semaforo");
        builder.HasIndex(x => x.SpItemId).IsUnique()
            .HasDatabaseName(RestriccionesCatalogos.ViajeSpItemIdUnico)
            .HasFilter("sp_item_id IS NOT NULL");

        // Solo un viaje Abierto o EnRevision por conductor, y otro por vehículo: evita abrir un segundo
        // viaje mientras el primero no se aprueba o se reabre.
        builder.HasIndex(x => x.ConductorId)
            .IsUnique()
            .HasDatabaseName(RestriccionesCatalogos.ConductorAbiertoUnico)
            .HasFilter("estado IN ('Abierto', 'EnRevision')");
        builder.HasIndex(x => x.VehiculoId)
            .IsUnique()
            .HasDatabaseName(RestriccionesCatalogos.VehiculoAbiertoUnico)
            .HasFilter("estado IN ('Abierto', 'EnRevision')");
    }
}
