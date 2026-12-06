using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class ClaveIdempotenciaConfiguration : IEntityTypeConfiguration<ClaveIdempotencia>
{
    public const string ClaveUnica = "ux_claves_idempotencia_usuario_clave";

    public void Configure(EntityTypeBuilder<ClaveIdempotencia> builder)
    {
        builder.ToTable("claves_idempotencia");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.UsuarioId).HasColumnName("usuario_id").IsRequired();
        builder.Property(x => x.Clave).HasColumnName("clave").IsRequired();
        builder.Property(x => x.Ruta).HasColumnName("ruta").HasMaxLength(300).IsRequired();
        builder.Property(x => x.HashCuerpo).HasColumnName("hash_cuerpo").HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(x => x.Estado).HasColumnName("estado").IsRequired();
        builder.Property(x => x.Respuesta).HasColumnName("respuesta").IsRequired();
        builder.Property(x => x.CreadaEn).HasColumnName("creada_en").IsRequired();

        builder.HasIndex(x => new { x.UsuarioId, x.Clave }).IsUnique().HasDatabaseName(ClaveUnica);
        builder.HasIndex(x => x.CreadaEn).HasDatabaseName("ix_claves_idempotencia_creada_en");
    }
}
