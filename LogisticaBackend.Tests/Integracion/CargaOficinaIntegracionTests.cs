using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LogisticaBackend.Auth;
using LogisticaBackend.Controllers;
using LogisticaBackend.Data;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Services;
using LogisticaBackend.Services.LecturaSoportes;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>
/// La oficina abre viajes y carga los soportes que el conductor mandó por WhatsApp o en papel: mismos controles que
/// la app (tipo real, tamaño, megapixeles, QR, duplicados contra todo el sistema), A18 y separación de funciones.
/// </summary>
[Collection(ColeccionIntegracion.Nombre)]
public class CargaOficinaIntegracionTests
{
    private readonly FabricaApi _fabrica;
    private readonly PostgresFixture? _postgres;

    public CargaOficinaIntegracionTests(PostgresFixture postgres)
    {
        _postgres = postgres;
        _fabrica = Fabricas.SharePoint(postgres);
        _fabrica.AzureSoportes.Disponible = true;
        _fabrica.AzureSoportes.FallarSiempre = null;
    }

    private Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> consulta) =>
        Sembrador.EnScopeAsync(_fabrica, sp => consulta(sp.GetRequiredService<AppDbContext>()));

    private Task<int> LeerAsync() =>
        Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<LectorSoportes>().LeerPendientesAsync(50));

    private static string PlacaNueva() =>
        $"{string.Concat(Enumerable.Range(0, 3).Select(_ => (char)('A' + Random.Shared.Next(26))))}{Random.Shared.Next(0, 1000):000}";

    /// <summary>Conductor y vehículo inventados, y un viaje abierto desde el panel en el modo pedido.</summary>
    private async Task<int> AbrirViajeAsync(ClienteApi cliente, string modo = "Soportes", decimal? anticipo = null)
    {
        var placa = PlacaNueva();
        var (conductorId, vehiculoId) = await DbAsync(async db =>
        {
            var c = new Conductor
            {
                Codigo = $"K{Random.Shared.Next(1_000_000, 9_999_999)}", NombreCompleto = "CONDUCTOR OFICINA PRUEBA",
                Cedula = Random.Shared.Next(100_000_000, 999_999_999).ToString(),
            };
            var v = new Vehiculo { Placa = placa };
            db.Conductores.Add(c);
            db.Vehiculos.Add(v);
            await db.SaveChangesAsync();
            return (c.Id, v.Id);
        });
        var r = await cliente.PostAsync("/api/viajes", new
        {
            conductorId, vehiculoId, origen = "MEDELLIN", destino = "BOGOTA", cliente = "CLIENTE INVENTADO", manifiesto = (string?)null,
            flete = 3_000_000m, fechaInicio = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-5)).AddDays(-2), modoLiquidacion = modo,
            anticipo, medioAnticipo = anticipo is null ? null : "Transferencia",
        });
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("id").GetInt32();
    }

    private sealed record Archivo(string Nombre, byte[] Bytes, string Tipo = "image/jpeg");

    private static async Task<HttpResponseMessage> CargarAsync(ClienteApi cliente, int viajeId, IEnumerable<Archivo> archivos,
        decimal valor = 45_000m, string canal = "WhatsApp", string tipo = "ReciboPOS", string? clave = null, DateOnly? fecha = null)
    {
        if (cliente.TokenCsrf is null) await cliente.PedirTokenCsrfAsync();
        var form = new MultipartFormDataContent
        {
            { new StringContent(tipo), "tipo" },
            { new StringContent(valor.ToString(System.Globalization.CultureInfo.InvariantCulture)), "valorDeclarado" },
            { new StringContent(canal), "canal" },
            { new StringContent("Llegó por el grupo de la oficina."), "nota" },
        };
        if (fecha is { } f) form.Add(new StringContent(f.ToString("yyyy-MM-dd")), "fechaAproximada");
        foreach (var a in archivos)
        {
            var contenido = new ByteArrayContent(a.Bytes);
            contenido.Headers.ContentType = new MediaTypeHeaderValue(a.Tipo);
            form.Add(contenido, "archivos", a.Nombre);
        }
        var mensaje = new HttpRequestMessage(HttpMethod.Post, $"/api/viajes/{viajeId}/soportes") { Content = form };
        mensaje.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
        mensaje.Headers.Add("Idempotency-Key", clave ?? Guid.NewGuid().ToString());
        return await cliente.Http.SendAsync(mensaje);
    }

    private static async Task<JsonElement> SoporteDe(ClienteApi cliente, int viajeId, int soporteId)
    {
        var lista = await (await cliente.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync();
        return lista.GetProperty("soportes").EnumerateArray().Single(s => s.GetProperty("id").GetInt32() == soporteId);
    }

    private static Archivo Foto(string semilla) => new($"{semilla}.jpg", ImagenesQr.FotoDeSemilla(semilla));

    // ------------------------------------------------------------------ abrir viaje

    [Fact]
    public async Task AbrirViaje_ConAnticipoYModoSoportes_QuedaCreadoPorLaOficina()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor, anticipo: 800_000m);
            var detalle = await (await revisor.GetAsync($"/api/viajes/{viajeId}")).JsonAsync();
            detalle.GetProperty("canalCreacion").GetString().ShouldBe("Panel");
            detalle.GetProperty("modoLiquidacion").GetString().ShouldBe("Soportes");
            detalle.GetProperty("anticipoTraslados").GetDecimal().ShouldBe(800_000m);
            var traslado = await DbAsync(db => db.Traslados.AsNoTracking().SingleAsync(t => t.ViajeId == viajeId));
            traslado.Valor.ShouldBe(800_000m);
        }
    }

    [Fact]
    public async Task LiquidarConSoportes_CambiaElModoYSeAudita_YDespuesYaNoSePuede()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor, modo: "Planilla");
            (await CargarAsync(revisor, viajeId, [Foto("planilla-modo")])).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var r = await revisor.PostAsync($"/api/viajes/{viajeId}/liquidar-con-soportes", new { motivo = "El conductor no tiene la app." });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await r.JsonAsync()).GetProperty("modoLiquidacion").GetString().ShouldBe("Soportes");
            (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.ViajeLiquidaConSoportes && a.EntidadId == viajeId.ToString())))
                .ShouldBe(1);

            (await revisor.PostAsync($"/api/viajes/{viajeId}/liquidar-con-soportes", new { motivo = (string?)null }))
                .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
    }

    // ------------------------------------------------------------------ carga

    [Fact]
    public async Task Cargar_UnaFoto_EntraALaColaConSnapshotY_A18()
    {
        var (revisor, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor);
            var foto = Foto("una-foto");
            var r = await CargarAsync(revisor, viajeId, [foto]);
            r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            var dto = await r.JsonAsync();
            dto.GetProperty("origen").GetString().ShouldBe("CargadoPorOficina");
            dto.GetProperty("canalRecepcion").GetString().ShouldBe("WhatsApp");
            dto.GetProperty("estado").GetString().ShouldBe("Recibido");
            dto.GetProperty("cargadoPorUsted").GetBoolean().ShouldBeTrue();
            dto.GetProperty("puedeCorregirCarga").GetBoolean().ShouldBeTrue();
            var soporteId = dto.GetProperty("id").GetInt32();

            var s = await DbAsync(db => db.Soportes.AsNoTracking().Include(x => x.Archivos).SingleAsync(x => x.Id == soporteId));
            s.SpItemId.ShouldBeNull();
            s.CargadoPorUsuarioId.ShouldBe(usuario.Id);
            s.CapturadoEn.ShouldBeNull();
            s.SnapshotOriginal.ShouldContain(s.Archivos.Single().Sha256);
            s.Archivos.Single().RutaAlmacen.ShouldNotContain("una-foto"); // el nombre del archivo no llega al disco
            (await DbAsync(db => db.Auditoria.CountAsync(a => a.Accion == AccionesAuditoria.SoporteCargadoPorOficina && a.EntidadId == soporteId.ToString())))
                .ShouldBe(1);

            _fabrica.AzureSoportes.Programar(foto.Bytes, new LecturaAzure(45_000m, "800197268-4", "ESTACION INVENTADA", null, 0.95m));
            await LeerAsync();
            var leido = await SoporteDe(revisor, viajeId, soporteId);
            leido.GetProperty("estado").GetString().ShouldBe("Leido");
            var marcas = leido.GetProperty("marcas").EnumerateArray().Select(m => m.GetProperty("tipo").GetString()).ToList();
            marcas.ShouldContain("A18");
            // La foto no trae EXIF ni fecha: no hay alertas por la hora de captura ni por la fecha.
            marcas.ShouldNotContain("A06");
            var a18 = await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.SoporteId == soporteId && a.Codigo == "A18"));
            a18.Nivel.ShouldBe(NivelAlerta.Amarilla);
            a18.Detalle.ShouldContain("WhatsApp");
        }
    }

    [Fact]
    public async Task Cargar_FrenteYRespaldo_YUnPdfConQr()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor);
            var r = await CargarAsync(revisor, viajeId, [Foto("frente"), new Archivo("respaldo.png", ImagenesQr.Png("respaldo sin datos"), "image/png")]);
            r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            (await r.JsonAsync()).GetProperty("archivos").GetArrayLength().ShouldBe(2);

            var cufe = ImagenesQr.Cufe(Guid.NewGuid().ToString());
            var pdf = ImagenesQr.PdfConQr(ImagenesQr.TextoConClaves(cufe: cufe, total: 45_000m, fecha: DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd")), paginas: 2, paginaConQr: 2);
            var rPdf = await CargarAsync(revisor, viajeId, [new Archivo("factura.pdf", pdf, "application/pdf")], tipo: "FacturaElectronica");
            rPdf.StatusCode.ShouldBe(HttpStatusCode.Created, await rPdf.Content.ReadAsStringAsync());
            var soporteId = (await rPdf.JsonAsync()).GetProperty("id").GetInt32();
            await LeerAsync();
            var s = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(x => x.Id == soporteId));
            s.Cufe.ShouldBe(cufe);
            s.FuenteLectura.ShouldBe(FuenteLectura.QR);
        }
    }

    [Fact]
    public async Task Cargar_TipoFalsoEnormeODemasiadosMegapixeles_SeRechaza()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor);
            // Dice ser JPG pero es un ejecutable (o texto): manda el contenido, no la extensión.
            var falso = new Archivo("factura.jpg", "MZ\u0090\u0000 esto no es una imagen"u8.ToArray());
            (await CargarAsync(revisor, viajeId, [falso])).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
            var heic = new Archivo("foto.heic", [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0], "image/heic");
            (await CargarAsync(revisor, viajeId, [heic])).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);

            var megapixeles = new Archivo("enorme.png", ImagenesQr.SoloEncabezadoPng(20_000, 20_000), "image/png");
            (await CargarAsync(revisor, viajeId, [megapixeles])).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            var grande = new Archivo("grande.jpg", [.. ImagenesQr.FotoDeSemilla("grande"), .. new byte[16 * 1024 * 1024]]);
            (await CargarAsync(revisor, viajeId, [grande])).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

            (await CargarAsync(revisor, viajeId, [])).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await CargarAsync(revisor, viajeId, Enumerable.Range(0, 5).Select(i => Foto($"cinco-{i}")))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await CargarAsync(revisor, viajeId, [Foto("canal-malo")], canal: "Telegrama")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeId))).ShouldBe(0);
        }
    }

    [Fact]
    public async Task Permisos_ConsultaNoCarga_RevisorYAdministradorSi()
    {
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var (consulta, _) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        using (admin)
        using (consulta)
        {
            var viajeId = await AbrirViajeAsync(admin);
            (await CargarAsync(consulta, viajeId, [Foto("consulta")])).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CargarAsync(admin, viajeId, [Foto("admin")])).StatusCode.ShouldBe(HttpStatusCode.Created);

            // Sin sesión (como un conductor, que no tiene cuenta en el panel): 401.
            using var anonimo = new ClienteApi(_fabrica);
            await anonimo.PedirTokenCsrfAsync();
            (await CargarAsync(anonimo, viajeId, [Foto("anonimo")])).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    [Theory]
    [InlineData(EstadoViaje.Aprobado)]
    [InlineData(EstadoViaje.Saldado)]
    public async Task ViajeAprobadoOSaldado_Devuelve409(EstadoViaje estado)
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor);
            await DbAsync(db => db.Viajes.Where(v => v.Id == viajeId).ExecuteUpdateAsync(s => s.SetProperty(v => v.Estado, estado)));
            var r = await CargarAsync(revisor, viajeId, [Foto($"cerrado-{estado}")]);
            r.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await r.JsonAsync()).GetProperty("detail").GetString().ShouldBe(CargaSoportesController.MensajeViajeCerrado);
        }
    }

    [Fact]
    public async Task MismaClaveDeIdempotencia_NoDuplica()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var viajeId = await AbrirViajeAsync(revisor);
            var clave = Guid.NewGuid().ToString();
            var foto = Foto("idempotente");
            var r1 = await CargarAsync(revisor, viajeId, [foto], clave: clave);
            var r2 = await CargarAsync(revisor, viajeId, [foto], clave: clave);
            r1.StatusCode.ShouldBe(HttpStatusCode.Created);
            r2.StatusCode.ShouldBe(HttpStatusCode.Created);
            (await r2.JsonAsync()).GetProperty("id").GetInt32().ShouldBe((await r1.JsonAsync()).GetProperty("id").GetInt32());
            (await DbAsync(db => db.Soportes.CountAsync(s => s.ViajeId == viajeId))).ShouldBe(1);

            // La misma clave con otro contenido no se acepta.
            (await CargarAsync(revisor, viajeId, [Foto("otra")], clave: clave)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
    }

    [Fact]
    public async Task MismaFotoEnDosViajes_DisparaElDuplicado()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var foto = Foto("duplicada");
            var viaje1 = await AbrirViajeAsync(revisor);
            var viaje2 = await AbrirViajeAsync(revisor);
            (await CargarAsync(revisor, viaje1, [foto])).StatusCode.ShouldBe(HttpStatusCode.Created);
            var r = await CargarAsync(revisor, viaje2, [foto]);
            r.StatusCode.ShouldBe(HttpStatusCode.Created);
            var segundo = (await r.JsonAsync()).GetProperty("id").GetInt32();
            (await DbAsync(db => db.AlertasViaje.AnyAsync(a => a.SoporteId == segundo && a.Codigo == "A04" && a.Estado == EstadoAlerta.Abierta))).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task FotoQueYaSubioLaApp_DisparaElDuplicado()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var foto = Foto("app-y-oficina");
            var viajeApp = await AbrirViajeAsync(revisor);
            // Un soporte "de la app": con elemento de SharePoint y sin datos de carga.
            await DbAsync(async db =>
            {
                var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(foto.Bytes));
                var s = new Domain.Entities.Soporte
                {
                    ViajeId = viajeApp, SpItemId = Random.Shared.Next(100_000, 900_000), Tipo = TipoSoporte.ReciboPOS, ValorConductor = 45_000m,
                    RecibidoEn = DateTime.UtcNow, Estado = EstadoSoporte.Recibido, SnapshotOriginal = "{}",
                };
                s.Archivos.Add(new SoporteArchivo
                {
                    NombreArchivo = "app.jpg", ContentType = "image/jpeg", TamanoBytes = foto.Bytes.Length, Sha256 = sha,
                    RutaAlmacen = $"K1/{viajeApp}/{sha}.jpg", RecibidoEn = DateTime.UtcNow,
                });
                db.Soportes.Add(s);
                await db.SaveChangesAsync();
                return s.Id;
            });
            var viajeOficina = await AbrirViajeAsync(revisor);
            var r = await CargarAsync(revisor, viajeOficina, [foto]);
            r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            var id = (await r.JsonAsync()).GetProperty("id").GetInt32();
            var a04 = await DbAsync(db => db.AlertasViaje.AsNoTracking().SingleAsync(a => a.SoporteId == id && a.Codigo == "A04"));
            a04.Nivel.ShouldBe(NivelAlerta.Roja);
        }
    }

    // ------------------------------------------------------------------ separación de funciones

    private async Task<(int ViajeId, int SoporteId, byte[] Foto)> CargadoYLeidoAsync(ClienteApi quienCarga, [CallerMemberName] string prueba = "")
    {
        var viajeId = await AbrirViajeAsync(quienCarga);
        var foto = Foto($"{prueba}-{Guid.NewGuid():N}");
        _fabrica.AzureSoportes.Programar(foto.Bytes, new LecturaAzure(45_000m, "800197268-4", "ESTACION INVENTADA", null, 0.95m));
        var r = await CargarAsync(quienCarga, viajeId, [foto]);
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        var soporteId = (await r.JsonAsync()).GetProperty("id").GetInt32();
        await LeerAsync();
        return (viajeId, soporteId, foto.Bytes);
    }

    [Fact]
    public async Task QuienCargaNoAcepta_OtraPersonaSi()
    {
        var (carga, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        var (otro, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (carga)
        using (otro)
        {
            var (viajeId, soporteId, _) = await CargadoYLeidoAsync(carga);
            var s = await SoporteDe(carga, viajeId, soporteId);
            var version = s.GetProperty("version").GetUInt32();
            var r = await carga.PostAsync($"/api/soportes/{soporteId}/aceptar", new { valorAceptado = 45_000m, version, justificacionCargaPropia = "Soy la única." });
            r.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await r.JsonAsync()).GetProperty("detail").GetString().ShouldBe(SoportesController.MensajeCargadoPorUsted);

            (await SoporteDe(otro, viajeId, soporteId)).GetProperty("cargadoPorUsted").GetBoolean().ShouldBeFalse();
            var ok = await otro.PostAsync($"/api/soportes/{soporteId}/aceptar", new { valorAceptado = 45_000m, version });
            ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task ConLaExcepcionActiva_AceptarLoPropioExigeJustificacionYSeAudita()
    {
        using var fabrica = new FabricaApi(_postgres!, "logistica_aprobar_lo_cargado", new() { ["Seguridad:PermitirAprobarLoCargado"] = "true" });
        fabrica.AzureSoportes.Disponible = true;
        var (admin, _) = await Sembrador.SesionAsync(fabrica, Roles.Administrador);
        using (admin)
        {
            var prueba = new CargaOficinaIntegracionTests(fabrica);
            var (viajeId, soporteId, _) = await prueba.CargadoYLeidoAsync(admin);
            var version = (await SoporteDe(admin, viajeId, soporteId)).GetProperty("version").GetUInt32();

            var sin = await admin.PostAsync($"/api/soportes/{soporteId}/aceptar", new { valorAceptado = 45_000m, version });
            sin.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await sin.JsonAsync()).GetProperty("errors").TryGetProperty("justificacionCargaPropia", out _).ShouldBeTrue();

            var con = await admin.PostAsync($"/api/soportes/{soporteId}/aceptar",
                new { valorAceptado = 45_000m, version, justificacionCargaPropia = "Única administradora esta semana." });
            con.StatusCode.ShouldBe(HttpStatusCode.OK, await con.Content.ReadAsStringAsync());
            var auditoria = await Sembrador.EnScopeAsync(fabrica, sp => sp.GetRequiredService<AppDbContext>().Auditoria.AsNoTracking()
                .SingleAsync(a => a.Accion == AccionesAuditoria.SoporteAceptadoPorQuienLoCargo && a.EntidadId == soporteId.ToString()));
            auditoria.Detalle!.ShouldContain("Única administradora esta semana.");
        }
    }

    // ------------------------------------------------------------------ corregir y borrar

    [Fact]
    public async Task CorregirYBorrar_SoloAntesDeLeer_YSoloQuienLoCargoOAdministrador()
    {
        var (carga, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        var (otro, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        var (admin, _) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        using (carga)
        using (otro)
        using (admin)
        {
            var viajeId = await AbrirViajeAsync(carga);
            var r = await CargarAsync(carga, viajeId, [Foto($"corregir-{Guid.NewGuid():N}")]);
            var dto = await r.JsonAsync();
            var soporteId = dto.GetProperty("id").GetInt32();
            var version = dto.GetProperty("version").GetUInt32();
            object Edicion(uint v) => new { tipo = "TiquetePeaje", valorDeclarado = 18_700m, canal = "Correspondencia", nota = "Corregido.", version = v };

            (await otro.PutAsync($"/api/soportes/{soporteId}/carga", Edicion(version))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var editado = await carga.PutAsync($"/api/soportes/{soporteId}/carga", Edicion(version));
            editado.StatusCode.ShouldBe(HttpStatusCode.OK, await editado.Content.ReadAsStringAsync());
            var e = await editado.JsonAsync();
            e.GetProperty("valorConductor").GetDecimal().ShouldBe(18_700m);
            e.GetProperty("canalRecepcion").GetString().ShouldBe("Correspondencia");
            // El snapshot original no cambia: sigue diciendo WhatsApp.
            (await DbAsync(db => db.Soportes.AsNoTracking().Where(s => s.Id == soporteId).Select(s => s.SnapshotOriginal).SingleAsync())).ShouldContain("WhatsApp");

            var borrar = await admin.PostAsync($"/api/soportes/{soporteId}/borrar", new { motivo = "Era de otro viaje.", version = e.GetProperty("version").GetUInt32() });
            borrar.StatusCode.ShouldBe(HttpStatusCode.NoContent, await borrar.Content.ReadAsStringAsync());
            (await (await carga.GetAsync($"/api/viajes/{viajeId}/soportes")).JsonAsync()).GetProperty("soportes").GetArrayLength().ShouldBe(0);
            var borrado = await DbAsync(db => db.Soportes.AsNoTracking().SingleAsync(s => s.Id == soporteId));
            borrado.Estado.ShouldBe(EstadoSoporte.Rechazado);
            borrado.BorradoEn.ShouldNotBeNull();
            (await DbAsync(db => db.Auditoria.CountAsync(a => a.EntidadId == soporteId.ToString()
                && (a.Accion == AccionesAuditoria.SoporteCargadoEditado || a.Accion == AccionesAuditoria.SoporteCargadoBorrado)))).ShouldBe(2);

            // Ya leído, no se corrige ni se borra.
            var (viaje2, leido, _) = await CargadoYLeidoAsync(carga);
            var v2 = (await SoporteDe(carga, viaje2, leido)).GetProperty("version").GetUInt32();
            (await carga.PutAsync($"/api/soportes/{leido}/carga", Edicion(v2))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await carga.PostAsync($"/api/soportes/{leido}/borrar", new { version = v2 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
    }

    [Fact]
    public async Task FotoBorrada_NoCuentaComoDuplicado()
    {
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        using (revisor)
        {
            var foto = Foto($"borrada-{Guid.NewGuid():N}");
            var viajeId = await AbrirViajeAsync(revisor);
            var primero = await (await CargarAsync(revisor, viajeId, [foto])).JsonAsync();
            (await revisor.PostAsync($"/api/soportes/{primero.GetProperty("id").GetInt32()}/borrar", new { version = primero.GetProperty("version").GetUInt32() }))
                .StatusCode.ShouldBe(HttpStatusCode.NoContent);
            var segundo = (await (await CargarAsync(revisor, viajeId, [foto])).JsonAsync()).GetProperty("id").GetInt32();
            (await DbAsync(db => db.AlertasViaje.AnyAsync(a => a.SoporteId == segundo && a.Codigo == "A04"))).ShouldBeFalse();
        }
    }

    // ------------------------------------------------------------------ constructor auxiliar

    private CargaOficinaIntegracionTests(FabricaApi fabrica) => _fabrica = fabrica;
}
