using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class AlertaViajeConfiguration : IEntityTypeConfiguration<AlertaViaje>
{
    public const string ClaveUnica = "ux_alertas_viaje_clave";

    public void Configure(EntityTypeBuilder<AlertaViaje> builder)
    {
        builder.ToTable("alertas_viaje", t =>
        {
            t.HasCheckConstraint("ck_alertas_codigo", "codigo ~ '^A[0-9]{2}$'");
            t.HasCheckConstraint("ck_alertas_valores_hash", "valores_hash ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_alertas_decision", "estado IN ('Abierta', 'Resuelta') OR (decidida_en IS NOT NULL AND comentario IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.ViajeId).HasColumnName("viaje_id").IsRequired();
        builder.Property(x => x.SoporteId).HasColumnName("soporte_id");
        builder.Property(x => x.Codigo).HasColumnName("codigo").HasMaxLength(3).IsRequired();
        builder.Property(x => x.Clave).HasColumnName("clave").HasMaxLength(100).IsRequired();
        builder.Property(x => x.Nivel).HasColumnName("nivel").HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.Detalle).HasColumnName("detalle").HasMaxLength(500).IsRequired();
        builder.Property(x => x.ValoresHash).HasColumnName("valores_hash").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Estado).HasColumnName("estado").HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.DecididaPor).HasColumnName("decidida_por");
        builder.Property(x => x.DecididaEn).HasColumnName("decidida_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Comentario).HasColumnName("comentario").HasMaxLength(500);
        builder.Property(x => x.CreadaEn).HasColumnName("creada_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.ActualizadaEn).HasColumnName("actualizada_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.Version).IsRowVersion();

        builder.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Soporte).WithMany().HasForeignKey(x => x.SoporteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.DecididaPor).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.ViajeId, x.Clave }).IsUnique().HasDatabaseName(ClaveUnica);
        builder.HasIndex(x => x.Estado).HasDatabaseName("ix_alertas_estado");
    }
}
