using LogisticaBackend.SharePoint;
using Shouldly;

namespace LogisticaBackend.Tests.SharePoint;

/// <summary>Bloque 4 de la fase 2: el falso en memoria se comporta como el sitio real en lo que usan los bloques 5 y 7.</summary>
public class SitioViajesFalsoTests
{
    private static readonly Guid C01 = Guid.Parse("c0100000-0000-0000-0000-000000000001");
    private static readonly Guid C02 = Guid.Parse("c0200000-0000-0000-0000-000000000002");

    private static Dictionary<string, object?> Viaje(string origen) => new() { [CamposSp.Origen] = origen, [CamposSp.Flete] = 1_000_000 };

    /// <summary>Lee todas las páginas desde el enlace dado y devuelve los elementos y el deltaLink final.</summary>
    private static async Task<(List<ElementoSp> Elementos, string DeltaLink, int Paginas)> LeerTodoAsync(SitioViajesFalso sitio, ListaSitio lista, string? enlace)
    {
        var elementos = new List<ElementoSp>();
        var paginas = 0;
        while (true)
        {
            var p = await sitio.LeerCambiosAsync(lista, enlace);
            paginas++;
            elementos.AddRange(p.Elementos);
            if (p.DeltaLink is { } delta) return (elementos, delta, paginas);
            enlace = p.SiguientePagina.ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task Delta_PaginaYLuegoSoloDevuelveLoNuevo()
    {
        var sitio = new SitioViajesFalso { TamanoPagina = 2 };
        for (var i = 0; i < 5; i++) sitio.CrearComo(C01, ListaSitio.Viajes, Viaje($"ORIGEN {i}"));

        var (todos, delta, paginas) = await LeerTodoAsync(sitio, ListaSitio.Viajes, null);
        todos.Count.ShouldBe(5);
        paginas.ShouldBe(3);
        todos.ShouldAllBe(e => e.CreadoPor == C01);
        MapeoSharePoint.AViaje(todos[0]).Flete.ShouldBe(1_000_000m);

        var sinCambios = await LeerTodoAsync(sitio, ListaSitio.Viajes, delta);
        sinCambios.Elementos.ShouldBeEmpty();

        sitio.EditarComo(ListaSitio.Viajes, 2, new Dictionary<string, object?> { [CamposSp.Destino] = "CALI" });
        var nuevo = sitio.CrearComo(C02, ListaSitio.Viajes, Viaje("PASTO"));
        var cambios = await LeerTodoAsync(sitio, ListaSitio.Viajes, sinCambios.DeltaLink);
        cambios.Elementos.Select(e => e.Id).ShouldBe([2, nuevo]);
        MapeoSharePoint.Texto(cambios.Elementos[0].Campos, CamposSp.Destino).ShouldBe("CALI");
    }

    [Fact]
    public async Task Delta_CambiosDuranteLaLecturaQuedanParaLaSiguienteRonda()
    {
        var sitio = new SitioViajesFalso { TamanoPagina = 1 };
        sitio.CrearComo(C01, ListaSitio.Viajes, Viaje("A"));
        sitio.CrearComo(C01, ListaSitio.Viajes, Viaje("B"));

        var primera = await sitio.LeerCambiosAsync(ListaSitio.Viajes, null);
        sitio.CrearComo(C01, ListaSitio.Viajes, Viaje("C")); // llega mientras se pagina
        var segunda = await sitio.LeerCambiosAsync(ListaSitio.Viajes, primera.SiguientePagina);

        primera.Elementos.Concat(segunda.Elementos).Select(e => e.Id).ShouldBe([1, 2]);
        var siguiente = await LeerTodoAsync(sitio, ListaSitio.Viajes, segunda.DeltaLink.ShouldNotBeNull());
        siguiente.Elementos.ShouldHaveSingleItem().Id.ShouldBe(3);
    }

    [Fact]
    public async Task EscriturasDelBackend_CuentanComoCambiosYQuedanRegistradas()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Viajes, Viaje("A"));
        var (_, delta, _) = await LeerTodoAsync(sitio, ListaSitio.Viajes, null);

        await sitio.ActualizarCamposAsync(ListaSitio.Viajes, id, new Dictionary<string, object?> { [CamposSp.IdSistema] = 42, [CamposSp.EstadoSistema] = "Abierto" });

        sitio.Campos(ListaSitio.Viajes, id)[CamposSp.IdSistema].ShouldBe(42m);
        sitio.Campos(ListaSitio.Viajes, id)[CamposSp.Origen].ShouldBe("A"); // lo del conductor no se toca
        sitio.Autor(ListaSitio.Viajes, id).ShouldBe(C01);
        var escritura = sitio.Escrituras.ShouldHaveSingleItem();
        (escritura.Lista, escritura.Id).ShouldBe((ListaSitio.Viajes, id));
        (await LeerTodoAsync(sitio, ListaSitio.Viajes, delta)).Elementos.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task Adjuntos_SeListanYDescargan()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Soportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "ReciboPOS" });
        sitio.Adjuntar(ListaSitio.Soportes, id, "b.jpg", [0xFF, 0xD8, 0xFF, 2]);
        sitio.Adjuntar(ListaSitio.Soportes, id, "a.jpg", [0xFF, 0xD8, 0xFF, 1]);

        (await sitio.ListarAdjuntosAsync(ListaSitio.Soportes, id)).Select(a => a.Nombre).ShouldBe(["a.jpg", "b.jpg"]);
        await using var s = await sitio.DescargarAdjuntoAsync(ListaSitio.Soportes, id, "a.jpg");
        using var copia = new MemoryStream();
        await s.CopyToAsync(copia);
        copia.ToArray().ShouldBe(new byte[] { 0xFF, 0xD8, 0xFF, 1 });

        (await Should.ThrowAsync<SitioViajesException>(() => sitio.DescargarAdjuntoAsync(ListaSitio.Soportes, id, "no.jpg"))).CodigoHttp.ShouldBe(404);
    }

    [Fact]
    public async Task Eliminado_ApareceEnElDeltaSinCampos()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Soportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "ReciboPOS" });
        var (_, delta, _) = await LeerTodoAsync(sitio, ListaSitio.Soportes, null);

        sitio.Eliminar(ListaSitio.Soportes, id);

        var e = (await LeerTodoAsync(sitio, ListaSitio.Soportes, delta)).Elementos.ShouldHaveSingleItem();
        e.Eliminado.ShouldBeTrue();
        e.Campos.ShouldBeEmpty();
        (await sitio.LeerElementoAsync(ListaSitio.Soportes, id)).ShouldBeNull();
    }

    [Fact]
    public async Task FallarProximas_SimulaUn429SoloEnLaOperacionIndicada()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Viajes, Viaje("A"));
        sitio.FallarProximas(1, "LeerCambios");

        (await sitio.LeerElementoAsync(ListaSitio.Viajes, id)).ShouldNotBeNull(); // otra operación no falla
        var ex = await Should.ThrowAsync<SitioViajesException>(() => sitio.LeerCambiosAsync(ListaSitio.Viajes, null));
        ex.EsLimite.ShouldBeTrue();
        (await sitio.LeerCambiosAsync(ListaSitio.Viajes, null)).Elementos.ShouldHaveSingleItem(); // se recupera
        sitio.Llamadas.ShouldBe(["LeerElemento", "LeerCambios", "LeerCambios"]);
    }

    [Fact]
    public async Task Placas_SeCreanComoLaAplicacionYSeListan()
    {
        var sitio = new SitioViajesFalso();
        var id = await sitio.CrearPlacaAsync("JYP108");
        (await sitio.ListarPlacasAsync()).ShouldBe(new Dictionary<string, int> { ["JYP108"] = id });
        sitio.Autor(ListaSitio.Placas, id).ShouldBe(SitioViajesFalso.IdAplicacion);
    }

    [Fact]
    public async Task Versiones_RegistranQuienHizoCadaCambioEnOrden()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Soportes, new Dictionary<string, object?> { [CamposSp.Tipo] = "ReciboPOS" });
        sitio.Adjuntar(ListaSitio.Soportes, id, "a.jpg", [0xFF, 0xD8, 0xFF, 1]);
        await sitio.ActualizarCamposAsync(ListaSitio.Soportes, id, new Dictionary<string, object?> { [CamposSp.EstadoSistema] = "Recibido" });

        var versiones = await sitio.ListarVersionesAsync(ListaSitio.Soportes, id);

        versiones.Select(v => v.ModificadoPor).ShouldBe([null, C01, C01]); // la más reciente primero
        versiones.Select(v => v.Id).ShouldBe(["3.0", "2.0", "1.0"]);
        versiones[0].ModificadoEn!.Value.ShouldBeGreaterThan(versiones[1].ModificadoEn!.Value);
        versiones[1].ModificadoEn!.Value.ShouldBeGreaterThan(versiones[2].ModificadoEn!.Value);
    }

    [Fact]
    public async Task AdjuntarConNombreRepetido_DejaDosAdjuntosConElMismoNombre()
    {
        var sitio = new SitioViajesFalso();
        var id = sitio.CrearComo(C01, ListaSitio.Soportes, new Dictionary<string, object?>());
        sitio.Adjuntar(ListaSitio.Soportes, id, "foto.jpg", [0xFF, 0xD8, 0xFF, 1]);
        sitio.Adjuntar(ListaSitio.Soportes, id, "foto.jpg", [0xFF, 0xD8, 0xFF, 2]); // Adjuntar normal reemplaza
        (await sitio.ListarAdjuntosAsync(ListaSitio.Soportes, id)).Count.ShouldBe(1);

        sitio.AdjuntarConNombreRepetido(ListaSitio.Soportes, id, "FOTO.jpg", [0xFF, 0xD8, 0xFF, 3]);
        (await sitio.ListarAdjuntosAsync(ListaSitio.Soportes, id)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task EnlaceDeOtraLista_SeRechaza()
    {
        var sitio = new SitioViajesFalso();
        var (_, delta, _) = await LeerTodoAsync(sitio, ListaSitio.Viajes, null);
        await Should.ThrowAsync<SitioViajesException>(() => sitio.LeerCambiosAsync(ListaSitio.Soportes, delta));
    }
}
