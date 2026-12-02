using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class JustificacionSinSoporteConfiguration : IEntityTypeConfiguration<JustificacionSinSoporte>
{
    public const string ValorPositivo = "ck_justificaciones_valor_positivo";
    public const string AnulacionCompleta = "ck_justificaciones_anulacion_completa";

    public void Configure(EntityTypeBuilder<JustificacionSinSoporte> builder)
    {
        builder.ToTable("justificaciones_sin_soporte", t =>
        {
            t.HasCheckConstraint(ValorPositivo, "valor > 0");
            t.HasCheckConstraint(AnulacionCompleta, "(anulada_en IS NULL) = (motivo_anulacion IS NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.ViajeId).HasColumnName("viaje_id").IsRequired();
        builder.Property(x => x.Categoria).HasColumnName("categoria").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Valor).HasColumnName("valor").HasPrecision(14, 2).IsRequired();
        builder.Property(x => x.Texto).HasColumnName("texto").HasMaxLength(500).IsRequired();
        builder.Property(x => x.CreadaPorUsuarioId).HasColumnName("creada_por_usuario_id");
        builder.Property(x => x.CreadaEn).HasColumnName("creada_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.AnuladaEn).HasColumnName("anulada_en").HasColumnType("timestamp with time zone");
        builder.Property(x => x.AnuladaPorUsuarioId).HasColumnName("anulada_por_usuario_id");
        builder.Property(x => x.MotivoAnulacion).HasColumnName("motivo_anulacion").HasMaxLength(500);
        builder.Property(x => x.Version).IsRowVersion();
        builder.Ignore(x => x.Vigente);

        builder.HasOne(x => x.Viaje).WithMany(v => v.Justificaciones).HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.CreadaPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Usuario>().WithMany().HasForeignKey(x => x.AnuladaPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ViajeId).HasDatabaseName("ix_justificaciones_viaje");
    }
}
