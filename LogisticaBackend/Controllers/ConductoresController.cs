using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using LogisticaBackend.Auth;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Validators;
using LogisticaBackend.DTOs;
using LogisticaBackend.Middleware;
using LogisticaBackend.Services;
using LogisticaBackend.Services.Idempotencia;

namespace LogisticaBackend.Controllers;

/// <summary>
/// Catálogo de conductores y su cuenta corriente. Lectura para cualquier rol autenticado; toda
/// escritura exige Administrador. La cédula se devuelve enmascarada salvo para ese rol.
/// </summary>
[ApiController]
[Route("api/conductores")]
[Produces("application/json")]
public class ConductoresController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ICuentaConductorService _cuenta;
    private readonly IAuditoriaService _auditoria;
    private readonly TimeProvider _reloj;
    private readonly Microsoft.AspNetCore.Identity.UserManager<Usuario> _userManager;
    private readonly SesionesUsuario _sesiones;

    public ConductoresController(AppDbContext db, ICuentaConductorService cuenta, IAuditoriaService auditoria, TimeProvider reloj,
        Microsoft.AspNetCore.Identity.UserManager<Usuario> userManager, SesionesUsuario sesiones)
    {
        _db = db;
        _cuenta = cuenta;
        _auditoria = auditoria;
        _reloj = reloj;
        _userManager = userManager;
        _sesiones = sesiones;
    }

    [HttpGet]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(IReadOnlyList<ConductorDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Listar([FromQuery] bool? activo, CancellationToken cancellationToken)
    {
        var query = _db.Conductores.AsNoTracking();
        if (activo is { } a) query = query.Where(c => c.Activo == a);

        var conductores = await query.OrderBy(c => c.Codigo).ToListAsync(cancellationToken);
        var accesos = await AccesosAsync(conductores, cancellationToken);
        // Una consulta para todos: es la primera pantalla del panel y antes se hacían dos por conductor.
        var saldos = await _cuenta.ObtenerSaldosAsync(cancellationToken);
        return Ok(conductores
            .Select(c => ADto(c, saldos.TryGetValue(c.Id, out var saldo) ? saldo : null, [], accesos))
            .ToList());
    }

    [HttpGet("{id:int}")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(ConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ObtenerPorId(int id, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();
        return Ok(await ADtoAsync(conductor, cancellationToken, incluirPartidas: true));
    }

    [HttpPost]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(ConductorDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Crear([FromBody] CrearConductorDto dto, CancellationToken cancellationToken)
    {
        var siguiente = await _db.Database.SqlQuery<int>($"SELECT nextval('seq_conductores_codigo') AS \"Value\"").SingleAsync(cancellationToken);
        var conductor = new Conductor
        {
            Codigo = "C" + siguiente.ToString("D2"),
            NombreCompleto = dto.NombreCompleto.Trim(),
            Cedula = dto.Cedula.Trim(),
        };
        _db.Conductores.Add(conductor);

        // Fase 3, bloque 7: el conductor y su auditoría en una sola transacción (la auditoría necesita el id).
        await using (var transaccion = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (EsCedulaDuplicada(ex))
            {
                return ErrorCedulaDuplicada();
            }
            _auditoria.Registrar(AccionesAuditoria.ConductorCreado, true, IdActual(), "Conductor", conductor.Id.ToString(), new { conductor.Codigo });
            await _db.SaveChangesAsync(cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
        }

        return CreatedAtAction(nameof(ObtenerPorId), new { id = conductor.Id }, await ADtoAsync(conductor, cancellationToken));
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(ConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Actualizar(int id, [FromBody] ActualizarConductorDto dto, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();

        conductor.NombreCompleto = dto.NombreCompleto.Trim();
        _auditoria.Registrar(AccionesAuditoria.ConductorActualizado, true, IdActual(), "Conductor", conductor.Id.ToString());
        await _db.SaveChangesAsync(cancellationToken);

        return Ok(await ADtoAsync(conductor, cancellationToken));
    }

    /// <summary>
    /// Vincula (o desvincula, con los dos campos nulos) la cuenta de Microsoft 365 del conductor.
    /// Un mismo id de objeto no puede quedar en dos conductores: 409.
    /// </summary>
    [HttpPut("{id:int}/cuenta-microsoft")]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(ConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> VincularCuentaMicrosoft(int id, [FromBody] VincularCuentaMicrosoftDto dto, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();

        var anterior = conductor.EntraObjectId;
        conductor.EntraObjectId = dto.EntraObjectId;
        conductor.CuentaMicrosoft = string.IsNullOrWhiteSpace(dto.CuentaMicrosoft) ? null : dto.CuentaMicrosoft.Trim().ToLowerInvariant();

        // Se audita el id de objeto (no el UPN) para no copiar datos personales en la bitácora. Fase 3,
        // bloque 7: en el mismo SaveChanges que el vínculo.
        var accion = dto.EntraObjectId is null ? AccionesAuditoria.CuentaMicrosoftDesvinculada : AccionesAuditoria.CuentaMicrosoftVinculada;
        _auditoria.Registrar(accion, true, IdActual(), "Conductor", conductor.Id.ToString(),
            new { EntraObjectIdAnterior = anterior, EntraObjectIdNuevo = conductor.EntraObjectId });
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (EsViolacionUnica(ex, Data.Configurations.RestriccionesCatalogos.EntraObjectIdUnico))
        {
            return Problemas.Validacion(HttpContext,
                new Dictionary<string, string[]> { ["entraObjectId"] = new[] { "Esa cuenta de Microsoft ya está vinculada a otro conductor." } },
                StatusCodes.Status409Conflict, "Cuenta ya vinculada", "Esa cuenta de Microsoft ya está vinculada a otro conductor.");
        }

        return Ok(await ADtoAsync(conductor, cancellationToken));
    }

    /// <summary>Nunca se borra un conductor: solo se desactiva.</summary>
    [HttpPost("{id:int}/desactivar")]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(ConductorDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Desactivar(int id, CancellationToken cancellationToken)
    {
        var conductor = await _db.Conductores.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (conductor is null) return NoEncontrado();

        await using (var transaccion = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            conductor.Activo = false;
            _auditoria.Registrar(AccionesAuditoria.ConductorDesactivado, true, IdActual(), "Conductor", conductor.Id.ToString());
            await _db.SaveChangesAsync(cancellationToken);
            // Un conductor inactivo tampoco entra a la app: se quita el acceso y se cierran sus sesiones.
            await AccesoConductoresController.QuitarAsync(_db, _userManager, _sesiones, _auditoria, conductor, IdActual(), "conductor_desactivado", cancellationToken);
            await transaccion.CommitAsync(cancellationToken);
        }
        _sesiones.OlvidarCache();

        return Ok(await ADtoAsync(conductor, cancellationToken));
    }

    [HttpPost("{id:int}/saldo-inicial")]
    [Idempotente]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(MovimientoSaldoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RegistrarSaldoInicial(int id, [FromBody] SaldoInicialDto dto, CancellationToken cancellationToken)
    {
        var movimiento = await _cuenta.RegistrarSaldoInicialAsync(id, dto.Valor, dto.FechaCorte, dto.Justificacion.Trim(), IdActual(), cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ADto(movimiento));
    }

    [HttpGet("{id:int}/movimientos")]
    [Authorize(Policy = Politicas.PuedeLeer)]
    [ProducesResponseType(typeof(PagedResultDto<MovimientoSaldoDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ObtenerMovimientos(int id, [FromQuery] int pagina = 1, [FromQuery] int tamano = 20, CancellationToken cancellationToken = default)
    {
        pagina = Math.Clamp(pagina, 1, ReglasComunes.PaginaMaxima); // sin tope, el salto se desborda (H19)
        tamano = Math.Clamp(tamano, 1, 100);

        var (items, total) = await _cuenta.ObtenerMovimientosAsync(id, pagina, tamano, cancellationToken);
        var totalPages = (int)Math.Ceiling(total / (double)tamano);
        return Ok(new PagedResultDto<MovimientoSaldoDto>(items.Select(ADto).ToList(), total, pagina, tamano, totalPages));
    }

    [HttpPost("{id:int}/pagos")]
    [Idempotente]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(MovimientoSaldoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RegistrarPago(int id, [FromBody] RegistrarPagoDto dto, CancellationToken cancellationToken)
    {
        var tipo = Enum.Parse<TipoPago>(dto.Tipo);
        var movimiento = await _cuenta.RegistrarPagoAsync(id, dto.ViajeId, tipo, dto.Valor, dto.Fecha,
            dto.Quincena, dto.Medio, dto.Nota, IdActual(), cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ADto(movimiento));
    }

    [HttpPost("{id:int}/ajustes")]
    [Idempotente]
    [Authorize(Policy = Politicas.SoloAdministrador)]
    [ProducesResponseType(typeof(MovimientoSaldoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RegistrarAjuste(int id, [FromBody] RegistrarAjusteDto dto, CancellationToken cancellationToken)
    {
        var movimiento = await _cuenta.RegistrarAjusteAsync(id, dto.Valor, dto.Justificacion.Trim(), IdActual(), cancellationToken);
        return StatusCode(StatusCodes.Status201Created, ADto(movimiento));
    }

    // ---------------------------------------------------------------- auxiliares

    /// <summary>
    /// Estado del acceso a la app de cada conductor (solo para el Administrador: los demás no lo ven). Una consulta
    /// para todos los usuarios de la lista.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, AccesoAppDto>?> AccesosAsync(IReadOnlyCollection<Conductor> conductores, CancellationToken cancellationToken)
    {
        if (!User.IsInRole(Roles.Administrador)) return null;
        var ids = conductores.Where(c => c.UsuarioId is not null).Select(c => c.UsuarioId!.Value).ToList();
        var usuarios = ids.Count == 0
            ? new Dictionary<Guid, Usuario>()
            : await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, cancellationToken);
        var ahora = _reloj.GetUtcNow();
        return conductores.ToDictionary(c => c.Id, c =>
            EstadoAcceso(c.UsuarioId is { } id && usuarios.TryGetValue(id, out var u) ? u : null, ahora));
    }

    public static AccesoAppDto EstadoAcceso(Usuario? usuario, DateTimeOffset ahora)
    {
        if (usuario is null || !usuario.Activo) return new AccesoAppDto("SinAcceso", usuario?.UltimoAcceso, null);
        if (usuario.LockoutEnd is { } fin && fin > ahora) return new AccesoAppDto("Bloqueado", usuario.UltimoAcceso, null);
        if (usuario.DebeCambiarPassword) return new AccesoAppDto("Pendiente", usuario.UltimoAcceso, usuario.PasswordTemporalExpiraEn);
        return new AccesoAppDto("Activo", usuario.UltimoAcceso, null);
    }

    private async Task<ConductorDto> ADtoAsync(Conductor c, CancellationToken cancellationToken, bool incluirPartidas = false)
    {
        var accesos = await AccesosAsync([c], cancellationToken);
        var tieneMovimientos = await _db.MovimientosSaldo.AsNoTracking().AnyAsync(m => m.ConductorId == c.Id, cancellationToken);
        decimal? saldo = tieneMovimientos ? await _cuenta.ObtenerSaldoAsync(c.Id, cancellationToken) : null;

        IReadOnlyList<PartidaPendienteDto> partidas = Array.Empty<PartidaPendienteDto>();
        if (incluirPartidas && tieneMovimientos)
        {
            var ahora = _reloj.GetUtcNow().UtcDateTime;
            partidas = (await _cuenta.ObtenerPartidasPendientesAsync(c.Id, cancellationToken))
                .Select(p => new PartidaPendienteDto(p.MovimientoOrigenId, p.ViajeId, p.Pendiente, p.CreadoEn, (int)(ahora - p.CreadoEn).TotalDays))
                .ToList();
        }

        return ADto(c, saldo, partidas, accesos);
    }

    /// <param name="saldo">Null si el conductor no tiene movimientos.</param>
    private ConductorDto ADto(Conductor c, decimal? saldo, IReadOnlyList<PartidaPendienteDto> partidas, IReadOnlyDictionary<int, AccesoAppDto>? accesos) =>
        new(c.Id, c.Codigo, c.NombreCompleto, Enmascarar(c.Cedula), EnmascararCuenta(c.CuentaMicrosoft),
            c.EntraObjectId is not null, c.Activo, c.CreadoEn, saldo ?? 0m, saldo is not null, partidas,
            accesos?.GetValueOrDefault(c.Id));

    private static MovimientoSaldoDto ADto(MovimientoSaldo m) =>
        new(m.Id, m.Tipo.ToString(), m.Valor, m.SaldoResultante, m.FechaCorte, m.Justificacion, m.ViajeId, m.PagoSaldoId, m.CreadoEn);

    /// <summary>"••••3223": solo los últimos 4 dígitos, salvo para el rol Administrador.</summary>
    private string Enmascarar(string cedula)
    {
        if (User.IsInRole(Roles.Administrador) || cedula.Length <= 4) return cedula;
        return new string('•', cedula.Length - 4) + cedula[^4..];
    }

    /// <summary>"c•••••••••@ejemplo.com": primera letra y dominio, salvo para el rol Administrador.</summary>
    private string? EnmascararCuenta(string? cuenta)
    {
        if (cuenta is null || User.IsInRole(Roles.Administrador)) return cuenta;
        return EnmascaradoCuenta.Aplicar(cuenta);
    }

    private static bool EsViolacionUnica(DbUpdateException ex, string restriccion) =>
        ex.InnerException is Npgsql.PostgresException pg
        && pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation
        && pg.ConstraintName == restriccion;

    private Guid? IdActual()
    {
        var valor = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(valor, out var id) ? id : null;
    }

    private static bool EsCedulaDuplicada(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException pg
        && pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation
        && pg.ConstraintName == Data.Configurations.RestriccionesCatalogos.CedulaUnica;

    private ObjectResult ErrorCedulaDuplicada() =>
        Problemas.Validacion(HttpContext, new Dictionary<string, string[]> { ["cedula"] = new[] { "Ya existe un conductor con esa cédula." } },
            StatusCodes.Status409Conflict, "Cédula duplicada", "Ya existe un conductor con esa cédula.");

    private ObjectResult NoEncontrado() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: "El conductor no existe.");
}
