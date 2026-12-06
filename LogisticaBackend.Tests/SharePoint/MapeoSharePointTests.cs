using System.Text.Json;
using LogisticaBackend.SharePoint;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions.Serialization;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>Bloque 4 de la fase 2: mapeo de los campos de SharePoint a tipos de .NET.</summary>
public class MapeoSharePointTests
{
    private static readonly Guid Conductor1 = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static ElementoSp Elemento(Dictionary<string, object?> campos) =>
        new(7, Conductor1, new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero), null, false, campos);

    [Fact]
    public void Normalizar_ConvierteValoresDeKiotaYQuitaMetadatos()
    {
        var crudo = new Dictionary<string, object>
        {
            ["@odata.etag"] = new UntypedString("\"abc,3\""),
            ["Origen"] = new UntypedString("BOGOTA"),
            ["Flete"] = new UntypedDouble(1_500_000.0),
            ["IdSistema"] = new UntypedInteger(42),
            ["Grande"] = new UntypedLong(9_000_000_000L),
            ["Activo"] = new UntypedBoolean(true),
            ["Vacio"] = new UntypedNull(),
            ["Opciones"] = new UntypedArray([new UntypedString("A"), new UntypedString("B")]),
        };

        var campos = MapeoSharePoint.Normalizar(crudo);

        campos.ShouldNotContainKey("@odata.etag");
        campos["Origen"].ShouldBe("BOGOTA");
        campos["Flete"].ShouldBe(1_500_000m);
        campos["IdSistema"].ShouldBe(42m);
        campos["Grande"].ShouldBe(9_000_000_000m);
        campos["Activo"].ShouldBe(true);
        campos["Vacio"].ShouldBeNull();
        campos["Opciones"].ShouldBe("""["A","B"]""");
    }

    [Fact]
    public void Normalizar_AceptaJsonElementYPrimitivos()
    {
        using var doc = JsonDocument.Parse("""{"n":12000.5,"s":"x","b":false,"z":null}""");
        var r = doc.RootElement;
        MapeoSharePoint.Valor(r.GetProperty("n")).ShouldBe(12000.5m);
        MapeoSharePoint.Valor(r.GetProperty("s")).ShouldBe("x");
        MapeoSharePoint.Valor(r.GetProperty("b")).ShouldBe(false);
        MapeoSharePoint.Valor(r.GetProperty("z")).ShouldBeNull();
        MapeoSharePoint.Valor(0.1 + 0.2).ShouldBe(0.3m); // sin ruido de double
        MapeoSharePoint.Valor(new DateTime(2026, 11, 1, 5, 0, 0, DateTimeKind.Utc)).ShouldBe("2026-11-01T05:00:00Z");
    }

    [Fact]
    public void AViaje_LeeBusquedaNumerosYFechasEnHoraDeColombia()
    {
        var v = MapeoSharePoint.AViaje(Elemento(new()
        {
            ["PlacaLookupId"] = "3",
            ["Origen"] = "  BOGOTA ",
            ["Destino"] = "MEDELLIN",
            ["Cliente"] = "CLIENTE UNO",
            ["Manifiesto"] = "",
            ["Flete"] = 1_500_000m,
            ["AnticipoDeclarado"] = 500_000m,
            ["FechaInicio"] = "2026-11-01T05:00:00Z",   // 1 de noviembre a medianoche en Colombia
            ["FechaFin"] = "2026-11-03T04:59:00Z",      // aún 2 de noviembre en Colombia
            ["EstadoApp"] = "EnviadoARevision",
        }));

        v.Id.ShouldBe(7);
        v.CreadoPor.ShouldBe(Conductor1);
        v.PlacaId.ShouldBe(3);
        v.Origen.ShouldBe("BOGOTA");
        v.Manifiesto.ShouldBeNull();
        v.Flete.ShouldBe(1_500_000m);
        v.AnticipoDeclarado.ShouldBe(500_000m);
        v.FechaInicio.ShouldBe(new DateOnly(2026, 11, 1));
        v.FechaFin.ShouldBe(new DateOnly(2026, 11, 2));
        v.EstadoApp.ShouldBe(CamposSp.EstadoAppEnviadoARevision);
    }

    [Fact]
    public void AViaje_CamposFaltantesOInvalidos_QuedanNulos()
    {
        var v = MapeoSharePoint.AViaje(Elemento(new() { ["PlacaLookupId"] = "3.5", ["Flete"] = "no es número", ["FechaInicio"] = "ayer" }));
        v.PlacaId.ShouldBeNull();
        v.Flete.ShouldBeNull();
        v.FechaInicio.ShouldBeNull();
        v.Destino.ShouldBeNull();
    }

    [Fact]
    public void ASoporte_LeeTodosLosCampos()
    {
        var s = MapeoSharePoint.ASoporte(Elemento(new()
        {
            ["ViajeLookupId"] = 12m,
            ["Tipo"] = "TiquetePeaje",
            ["ValorConductor"] = 18_700m,
            ["Categoria"] = "PEAJES",
            ["Nota"] = "Peaje 1",
            ["NombreVendedor"] = "VENDEDOR",
            ["DocumentoVendedor"] = "123",
            ["CelularVendedor"] = "3000000000",
            ["CapturadoEn"] = "2026-11-02T13:45:10Z",
        }));
        s.ViajeId.ShouldBe(12);
        s.Tipo.ShouldBe("TiquetePeaje");
        s.ValorConductor.ShouldBe(18_700m);
        s.Categoria.ShouldBe("PEAJES");
        s.CelularVendedor.ShouldBe("3000000000");
        s.CapturadoEn.ShouldBe(new DateTimeOffset(2026, 11, 2, 13, 45, 10, TimeSpan.Zero));
        s.Listo.ShouldBeFalse(); // sin el campo cuenta como No
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData("true", true)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("quizas", false)]
    [InlineData(null, false)]
    public void ASoporte_Listo(object? valor, bool esperado) =>
        MapeoSharePoint.ASoporte(Elemento(new() { ["Listo"] = valor })).Listo.ShouldBe(esperado);

    [Fact]
    public void ASoporte_ListoComoNumero() =>
        MapeoSharePoint.ASoporte(Elemento(new() { ["Listo"] = 1m })).Listo.ShouldBeTrue();

    [Fact]
    public void AReporte_Y_APerfil()
    {
        var r = MapeoSharePoint.AReporte(Elemento(new()
        {
            ["Tipo"] = "TrasladoFaltante", ["ViajeLookupId"] = "4", ["Valor"] = 200_000m, ["Fecha"] = "2026-11-05T05:00:00Z", ["Nota"] = "No llegó",
        }));
        r.Tipo.ShouldBe("TrasladoFaltante");
        r.ViajeId.ShouldBe(4);
        r.Valor.ShouldBe(200_000m);
        r.Fecha.ShouldBe(new DateOnly(2026, 11, 5));

        MapeoSharePoint.APerfil(Elemento(new())).CreadoPor.ShouldBe(Conductor1);
    }

    [Fact]
    public void AElemento_DesdeListItemDeGraph()
    {
        var item = new ListItem
        {
            Id = "15",
            CreatedBy = new IdentitySet { User = new Identity { Id = Conductor1.ToString() } },
            CreatedDateTime = new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero),
            Fields = new FieldValueSet { AdditionalData = new Dictionary<string, object> { ["Title"] = new UntypedString("JYP108") } },
        };
        var e = SitioViajesGraph.AElemento(item);

        e.ShouldNotBeNull();
        e.Id.ShouldBe(15);
        e.CreadoPor.ShouldBe(Conductor1);
        e.Eliminado.ShouldBeFalse();
        e.Campos["Title"].ShouldBe("JYP108");

        var borrado = SitioViajesGraph.AElemento(new ListItem { Id = "16", Deleted = new Deleted { State = "deleted" } });
        borrado!.Eliminado.ShouldBeTrue();
        borrado.CreadoPor.ShouldBeNull();

        SitioViajesGraph.AElemento(new ListItem { Id = "abc" }).ShouldBeNull();
    }

    [Fact]
    public void AIso_FormatoUtc() =>
        MapeoSharePoint.AIso(new DateTime(2026, 11, 28, 22, 5, 9, DateTimeKind.Utc)).ShouldBe("2026-11-28T22:05:09Z");

    [Theory]
    [InlineData("a\0b", "ab")]
    [InlineData("a\u0001\u001b\u007f\u0085b", "ab")]
    [InlineData("línea 1\r\nlínea 2\tfin", "línea 1\r\nlínea 2\tfin")]
    [InlineData("sin controles", "sin controles")]
    public void QuitarControles_DejaTabulacionYSaltosDeLinea(string entrada, string esperado) =>
        MapeoSharePoint.QuitarControles(entrada).ShouldBe(esperado);

    [Fact]
    public void Texto_SoloControles_EsNull() =>
        MapeoSharePoint.Texto(new Dictionary<string, object?> { ["Nota"] = " \0\u0001 " }, "Nota").ShouldBeNull();
}
