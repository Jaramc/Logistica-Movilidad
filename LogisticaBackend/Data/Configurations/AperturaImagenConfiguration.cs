using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class AperturaImagenConfiguration : IEntityTypeConfiguration<AperturaImagen>
{
    public void Configure(EntityTypeBuilder<AperturaImagen> builder)
    {
        builder.ToTable("aperturas_imagen");
        builder.HasKey(x => x.Sha256);
        builder.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.Intentos).HasColumnName("intentos").IsRequired();
    }
}
