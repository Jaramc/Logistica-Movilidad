using LogisticaBackend.SharePoint.Sincronizacion;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>H38: qué errores de la base se reintentan en el siguiente ciclo y cuáles detienen el elemento (H24).</summary>
public class ErroresTransitoriosBaseDatosTests
{
    private static PostgresException Pg(string sqlState) => new("mensaje", "ERROR", "ERROR", sqlState);

    [Theory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    [InlineData(PostgresErrorCodes.LockNotAvailable)]
    [InlineData(PostgresErrorCodes.QueryCanceled)]
    [InlineData(PostgresErrorCodes.TooManyConnections)]
    [InlineData(PostgresErrorCodes.AdminShutdown)]
    public void ErroresQueSeArreglanReintentando_SonTransitorios(string sqlState)
    {
        SincronizadorSharePoint.EsTransitorioBaseDatos(Pg(sqlState)).ShouldBeTrue();
        // Tal como llegan de EF: envueltos.
        SincronizadorSharePoint.EsTransitorioBaseDatos(new DbUpdateException("x", Pg(sqlState))).ShouldBeTrue();
        SincronizadorSharePoint.EsTransitorioBaseDatos(new InvalidOperationException("x", new DbUpdateException("y", Pg(sqlState)))).ShouldBeTrue();
    }

    [Fact]
    public void ConflictoDeVersion_EsTransitorio() =>
        SincronizadorSharePoint.EsTransitorioBaseDatos(new DbUpdateConcurrencyException("xmin")).ShouldBeTrue();

    [Fact]
    public void TiempoAgotado_EsTransitorio() =>
        SincronizadorSharePoint.EsTransitorioBaseDatos(new NpgsqlException("x", new TimeoutException())).ShouldBeTrue();

    [Theory]
    [InlineData(PostgresErrorCodes.CharacterNotInRepertoire)] // un NUL en un texto (H24)
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.CheckViolation)]
    [InlineData(PostgresErrorCodes.StringDataRightTruncation)]
    [InlineData(PostgresErrorCodes.DatetimeFieldOverflow)]
    public void ErroresDeLosDatos_NoSonTransitorios(string sqlState)
    {
        SincronizadorSharePoint.EsTransitorioBaseDatos(Pg(sqlState)).ShouldBeFalse();
        SincronizadorSharePoint.EsTransitorioBaseDatos(new DbUpdateException("x", Pg(sqlState))).ShouldBeFalse();
    }

    [Fact]
    public void OtrosErrores_NoSonTransitorios()
    {
        SincronizadorSharePoint.EsTransitorioBaseDatos(new InvalidOperationException("x")).ShouldBeFalse();
        SincronizadorSharePoint.EsTransitorioBaseDatos(new FormatException("x")).ShouldBeFalse();
    }
}
