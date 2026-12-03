using LogisticaBackend.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LogisticaBackend.Data.Configurations;

public class SesionUsuarioConfiguration : IEntityTypeConfiguration<SesionUsuario>
{
    public void Configure(EntityTypeBuilder<SesionUsuario> builder)
    {
        builder.ToTable("sesiones_usuario");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.UsuarioId).HasColumnName("usuario_id").IsRequired();
        builder.Property(x => x.CreadaEn).HasColumnName("creada_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.UltimoUsoEn).HasColumnName("ultimo_uso_en").HasColumnType("timestamp with time zone").IsRequired();
        builder.Property(x => x.Ip).HasColumnName("ip").HasMaxLength(45);
        builder.Property(x => x.Agente).HasColumnName("agente").HasMaxLength(60);
        builder.Property(x => x.RevocadaEn).HasColumnName("revocada_en").HasColumnType("timestamp with time zone");

        builder.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.UsuarioId).HasDatabaseName("ix_sesiones_usuario_usuario_id");
    }
}
