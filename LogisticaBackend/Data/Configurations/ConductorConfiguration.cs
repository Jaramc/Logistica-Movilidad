using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.Data.Configurations;

public class ConductorConfiguration : IEntityTypeConfiguration<Conductor>
{
    public void Configure(EntityTypeBuilder<Conductor> builder)
    {
        builder.ToTable("conductores", t =>
        {
            t.HasCheckConstraint(RestriccionesCatalogos.CedulaFormato, "cedula ~ '^[0-9]{6,12}$'");
            t.HasCheckConstraint(RestriccionesCatalogos.ConsentimientoCompleto,
                "(version_consentimiento IS NULL) = (consentimiento_aceptado_en IS NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(x => x.Codigo).HasColumnName("codigo").HasMaxLength(10).IsRequired();
        builder.Property(x => x.NombreCompleto).HasColumnName("nombre_completo").HasMaxLength(150).IsRequired();
        builder.Property(x => x.Cedula).HasColumnName("cedula").HasMaxLength(12).IsRequired();
        builder.Property(x => x.EntraObjectId).HasColumnName("entra_object_id");
        builder.Property(x => x.CuentaMicrosoft).HasColumnName("cuenta_microsoft").HasMaxLength(200);
        builder.Property(x => x.Activo).HasColumnName("activo").HasDefaultValue(true).IsRequired();
        builder.Property(x => x.UsuarioId).HasColumnName("usuario_id");
        builder.Property(x => x.VersionConsentimiento).HasColumnName("version_consentimiento").HasMaxLength(20);
        builder.Property(x => x.ConsentimientoAceptadoEn).HasColumnName("consentimiento_aceptado_en").HasColumnType("timestamp with time zone");

        builder.Property(x => x.CreadoEn)
            .HasColumnName("creado_en")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");

        builder.HasIndex(x => x.Codigo).IsUnique().HasDatabaseName(RestriccionesCatalogos.CodigoUnico);
        builder.HasIndex(x => x.Cedula).IsUnique().HasDatabaseName(RestriccionesCatalogos.CedulaUnica);
        builder.HasIndex(x => x.EntraObjectId).IsUnique()
            .HasDatabaseName(RestriccionesCatalogos.EntraObjectIdUnico)
            .HasFilter("entra_object_id IS NOT NULL");
        builder.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.UsuarioId).IsUnique()
            .HasDatabaseName(RestriccionesCatalogos.ConductorUsuarioUnico)
            .HasFilter("usuario_id IS NOT NULL");
    }
}
