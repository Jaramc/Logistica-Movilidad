using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class ExpedienteViajeConfiguration : IEntityTypeConfiguration<ExpedienteViaje>
{
    public const string NumeroUnico = "ux_expedientes_viaje_numero";

    public void Configure(EntityTypeBuilder<ExpedienteViaje> builder)
    {
        builder.ToTable("expedientes_viaje", t =>
        {
            t.HasCheckConstraint("ck_expedientes_sha256_json", "sha256_json ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_expedientes_sha256_pdf", "sha256_pdf ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_expedientes_numero", "numero >= 1");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.ViajeId).HasColumnName("viaje_id").IsRequired();
        builder.Property(x => x.Numero).HasColumnName("numero").IsRequired();
        builder.Property(x => x.Json).HasColumnName("json").HasColumnType("text").IsRequired();
        builder.Property(x => x.Sha256Json).HasColumnName("sha256_json").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.RutaPdf).HasColumnName("ruta_pdf").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Sha256Pdf).HasColumnName("sha256_pdf").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.TamanoPdf).HasColumnName("tamano_pdf").IsRequired();
        builder.Property(x => x.GeneradoEn).HasColumnName("generado_en").HasColumnType("timestamp with time zone").IsRequired();

        builder.HasOne(x => x.Viaje).WithMany().HasForeignKey(x => x.ViajeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ViajeId, x.Numero }).IsUnique().HasDatabaseName(NumeroUnico);
    }
}
