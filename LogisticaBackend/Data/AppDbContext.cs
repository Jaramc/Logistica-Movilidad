using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Data.Configurations;

namespace LogisticaBackend.Data;

public class AppDbContext : IdentityDbContext<Usuario, IdentityRole<Guid>, Guid>
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<PlanillaViaje> Planillas => Set<PlanillaViaje>();
    public DbSet<GastoDetalle> GastosDetalle => Set<GastoDetalle>();

    /// <summary>Solo inserción (ver RegistroAuditoria).</summary>
    public DbSet<RegistroAuditoria> Auditoria => Set<RegistroAuditoria>();

    /// <summary>Sesiones revocables (ver SesionUsuario).</summary>
    /// <summary>Intentos de abrir imágenes que no han terminado (H31).</summary>
    public DbSet<AperturaImagen> AperturasImagen => Set<AperturaImagen>();

    public DbSet<SesionUsuario> SesionesUsuario => Set<SesionUsuario>();

    /// <summary>Envíos ya registrados (H39): la misma clave no repite la operación.</summary>
    public DbSet<ClaveIdempotencia> ClavesIdempotencia => Set<ClaveIdempotencia>();

    public DbSet<Conductor> Conductores => Set<Conductor>();
    public DbSet<Vehiculo> Vehiculos => Set<Vehiculo>();
    public DbSet<Viaje> Viajes => Set<Viaje>();
    public DbSet<Traslado> Traslados => Set<Traslado>();
    public DbSet<PagoSaldo> PagosSaldo => Set<PagoSaldo>();

    /// <summary>Solo inserción (ver MovimientoSaldo).</summary>
    public DbSet<MovimientoSaldo> MovimientosSaldo => Set<MovimientoSaldo>();

    // Bandeja de soportes (fase 2)
    public DbSet<Soporte> Soportes => Set<Soporte>();

    /// <summary>Solo inserción (ver SoporteArchivo).</summary>
    public DbSet<SoporteArchivo> SoporteArchivos => Set<SoporteArchivo>();
    public DbSet<ReporteConductor> ReportesConductor => Set<ReporteConductor>();
    public DbSet<PerfilSharePoint> PerfilesSharePoint => Set<PerfilSharePoint>();
    public DbSet<SyncEstado> SyncEstados => Set<SyncEstado>();
    public DbSet<VersionSharePointProcesada> VersionesSharePointProcesadas => Set<VersionSharePointProcesada>();
    public DbSet<ElementoDetenidoSharePoint> ElementosDetenidosSharePoint => Set<ElementoDetenidoSharePoint>();
    public DbSet<FalloTransitorioSharePoint> FallosTransitoriosSharePoint => Set<FalloTransitorioSharePoint>();
    public DbSet<PublicacionElemento> PublicacionesElementos => Set<PublicacionElemento>();
    public DbSet<PublicacionPendiente> PublicacionesPendientes => Set<PublicacionPendiente>();

    // Conciliación (fase 3)
    /// <summary>Se anulan, nunca se borran (trigger).</summary>
    public DbSet<JustificacionSinSoporte> JustificacionesSinSoporte => Set<JustificacionSinSoporte>();
    public DbSet<AlertaViaje> AlertasViaje => Set<AlertaViaje>();

    /// <summary>Solo inserción (ver ExpedienteViaje).</summary>
    public DbSet<ExpedienteViaje> ExpedientesViaje => Set<ExpedienteViaje>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new ClaveIdempotenciaConfiguration());
        modelBuilder.ApplyConfiguration(new PlanillaViajeConfiguration());
        modelBuilder.ApplyConfiguration(new GastoDetalleConfiguration());
        modelBuilder.ApplyConfiguration(new UsuarioConfiguration());
        modelBuilder.ApplyConfiguration(new SesionUsuarioConfiguration());
        modelBuilder.ApplyConfiguration(new AperturaImagenConfiguration());
        modelBuilder.ApplyConfiguration(new RegistroAuditoriaConfiguration());
        modelBuilder.ApplyConfiguration(new ConductorConfiguration());
        modelBuilder.ApplyConfiguration(new VehiculoConfiguration());
        modelBuilder.ApplyConfiguration(new ViajeConfiguration());
        modelBuilder.ApplyConfiguration(new JustificacionSinSoporteConfiguration());
        modelBuilder.ApplyConfiguration(new AlertaViajeConfiguration());
        modelBuilder.ApplyConfiguration(new ExpedienteViajeConfiguration());
        modelBuilder.ApplyConfiguration(new TrasladoConfiguration());
        modelBuilder.ApplyConfiguration(new PagoSaldoConfiguration());
        modelBuilder.ApplyConfiguration(new MovimientoSaldoConfiguration());
        modelBuilder.ApplyConfiguration(new SoporteConfiguration());
        modelBuilder.ApplyConfiguration(new SoporteArchivoConfiguration());
        modelBuilder.ApplyConfiguration(new ReporteConductorConfiguration());
        modelBuilder.ApplyConfiguration(new PerfilSharePointConfiguration());
        modelBuilder.ApplyConfiguration(new SyncEstadoConfiguration());
        modelBuilder.ApplyConfiguration(new VersionSharePointProcesadaConfiguration());
        modelBuilder.ApplyConfiguration(new ElementoDetenidoSharePointConfiguration());
        modelBuilder.ApplyConfiguration(new FalloTransitorioSharePointConfiguration());
        modelBuilder.ApplyConfiguration(new PublicacionElementoConfiguration());
        modelBuilder.ApplyConfiguration(new PublicacionPendienteConfiguration());

        // Código corto del conductor (C01, C02, …): una secuencia evita condiciones de carrera al
        // crear conductores en paralelo; ConductoresController la usa para formatear el código.
        modelBuilder.HasSequence<int>("seq_conductores_codigo").StartsAt(1);

        // Cuatro vehículos FICTICIOS de ejemplo. Los vehículos y conductores reales los crea la administradora desde
        // el panel: el repositorio es público y no lleva placas, cédulas ni nombres reales. Las bases migradas antes
        // de diciembre de 2026 conservan las placas que ya tenían: no hay migración que las cambie, y no debe haberla
        // (no toque este HasData: una migración generada a partir de él actualizaría los vehículos 1 a 4 en producción).
        modelBuilder.Entity<Vehiculo>().HasData(
            new Vehiculo { Id = 1, Placa = "FKP217", Tipo = "Tractomula", CategoriaPeaje = null, Activo = true },
            new Vehiculo { Id = 2, Placa = "FKP364", Tipo = "Tractomula", CategoriaPeaje = null, Activo = true },
            new Vehiculo { Id = 3, Placa = "GGG831", Tipo = "Tractomula", CategoriaPeaje = null, Activo = true },
            new Vehiculo { Id = 4, Placa = "FTW925", Tipo = "Tractomula", CategoriaPeaje = null, Activo = true });

        // Tablas de Identity con nombres en español y snake_case.
        modelBuilder.Entity<IdentityRole<Guid>>().ToTable("roles");
        modelBuilder.Entity<IdentityUserRole<Guid>>().ToTable("usuarios_roles");
        modelBuilder.Entity<IdentityUserClaim<Guid>>().ToTable("usuarios_claims");
        modelBuilder.Entity<IdentityUserLogin<Guid>>().ToTable("usuarios_logins");
        modelBuilder.Entity<IdentityUserToken<Guid>>().ToTable("usuarios_tokens");
        modelBuilder.Entity<IdentityRoleClaim<Guid>>().ToTable("roles_claims");
    }
}
