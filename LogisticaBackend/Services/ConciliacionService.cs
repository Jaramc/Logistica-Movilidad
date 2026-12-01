using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LogisticaBackend.Services;

public interface IConciliacionService
{
    /// <summary>
    /// Lee de Postgres la planilla, los soportes aceptados, las justificaciones vigentes y los
    /// traslados del viaje, y calcula la conciliación (ConciliacionViaje). Es la que usa el cierre.
    /// </summary>
    Task<ResultadoConciliacion> CalcularAsync(int viajeId, decimal flete, CancellationToken cancellationToken = default);

    /// <summary>
    /// La misma conciliación, contando además los soportes leídos y sin revisar (con el valor leído).
    /// Su saldo calculado es el SaldoEstimado que se publica al conductor.
    /// </summary>
    Task<ResultadoConciliacion> CalcularEstimadoAsync(int viajeId, decimal flete, CancellationToken cancellationToken = default);
}

public sealed class ConciliacionService : IConciliacionService
{
    private readonly AppDbContext _db;
    private readonly LiquidacionesOptions _opciones;

    public ConciliacionService(AppDbContext db, IOptions<LiquidacionesOptions> opciones)
    {
        _db = db;
        _opciones = opciones.Value;
    }

    public Task<ResultadoConciliacion> CalcularAsync(int viajeId, decimal flete, CancellationToken cancellationToken = default) =>
        CalcularAsync(viajeId, flete, incluirLeidos: false, cancellationToken);

    public Task<ResultadoConciliacion> CalcularEstimadoAsync(int viajeId, decimal flete, CancellationToken cancellationToken = default) =>
        CalcularAsync(viajeId, flete, incluirLeidos: true, cancellationToken);

    private async Task<ResultadoConciliacion> CalcularAsync(int viajeId, decimal flete, bool incluirLeidos, CancellationToken cancellationToken)
    {
        var planilla = await _db.Planillas.AsNoTracking()
            .Where(p => p.ViajeId == viajeId)
            .Select(p => new { p.TotalGastos, p.TotalGastosDeclarado, p.SaldoNuevoDeclarado, Gastos = p.Gastos.Select(g => new { g.ConceptoCanonico, g.Valor }).ToList() })
            .FirstOrDefaultAsync(cancellationToken);

        // La categoría corregida al aceptar manda sobre la que eligió el conductor.
        var soportes = await _db.Soportes.AsNoTracking()
            .Where(s => s.ViajeId == viajeId)
            .Where(s => (s.Estado == EstadoSoporte.Aceptado && s.ValorAceptado != null)
                || (incluirLeidos && s.Estado == EstadoSoporte.Leido && s.ValorLeido != null))
            .Select(s => new SoporteConciliado(
                s.CategoriaCorregida ?? s.CategoriaConductor ?? string.Empty,
                s.Estado == EstadoSoporte.Aceptado ? s.ValorAceptado!.Value : s.ValorLeido!.Value))
            .ToListAsync(cancellationToken);

        var justificaciones = await _db.JustificacionesSinSoporte.AsNoTracking()
            .Where(j => j.ViajeId == viajeId && j.AnuladaEn == null)
            .Select(j => new JustificacionConciliada(j.Categoria, j.Valor))
            .ToListAsync(cancellationToken);

        var traslados = await _db.Traslados.AsNoTracking()
            .Where(t => t.ViajeId == viajeId)
            .Select(t => t.Valor)
            .ToListAsync(cancellationToken);

        return ConciliacionViaje.Calcular(new EntradaConciliacion(
            planilla?.Gastos.Select(g => new RenglonDeclarado(g.ConceptoCanonico, g.Valor)).ToList() ?? [],
            soportes,
            justificaciones,
            traslados,
            flete,
            _opciones.PorcentajeFlete,
            _opciones.RedondeoPorcentaje,
            // Lo escrito en papel; si no se transcribió, el total de los renglones.
            planilla is null ? null : planilla.TotalGastosDeclarado ?? planilla.TotalGastos,
            planilla?.SaldoNuevoDeclarado));
    }
}
