using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LogisticaBackend.Auth;
using LogisticaBackend.Configuration;
using LogisticaBackend.Data;
using LogisticaBackend.Services;
using LogisticaBackend.Tests.Integracion.Infraestructura;
using LogisticaBackend.Tests.LecturaSoportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;
using SkiaSharp;

namespace LogisticaBackend.Tests.Integracion;

/// <summary>Foto de perfil: qué archivos entran, qué queda guardado y quién puede cambiarla, quitarla y verla.</summary>
[Collection(ColeccionIntegracion.Nombre)]
public class FotoPerfilTests(PostgresFixture postgres)
{
    private readonly FabricaApi _fabrica = Fabricas.Principal(postgres);

    private static string Ruta(Guid id) => $"/api/usuarios/{id}/foto";

    /// <summary>Mitad izquierda roja y mitad derecha azul (o arriba y abajo).</summary>
    private static byte[] Imagen(SKEncodedImageFormat formato, int ancho = 400, int alto = 300, bool vertical = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(ancho, alto, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var lienzo = new SKCanvas(bitmap))
        {
            lienzo.Clear(SKColors.Blue);
            using var rojo = new SKPaint { Color = SKColors.Red };
            lienzo.DrawRect(vertical ? SKRect.Create(ancho, alto / 2f) : SKRect.Create(ancho / 2f, alto), rojo);
        }
        using var imagen = SKImage.FromBitmap(bitmap);
        using var datos = imagen.Encode(formato, 95);
        return datos.ToArray();
    }

    /// <summary>JPEG con un bloque EXIF de verdad: orientación 6 (girar 90° a la derecha) y coordenadas GPS.</summary>
    private static byte[] JpegConGps()
    {
        var jpeg = Imagen(SKEncodedImageFormat.Jpeg);
        using var tiff = new MemoryStream();
        using var w = new BinaryWriter(tiff);
        void Entrada(ushort etiqueta, ushort tipo, uint cantidad, uint valor) { w.Write(etiqueta); w.Write(tipo); w.Write(cantidad); w.Write(valor); }
        w.Write("II"u8); w.Write((ushort)42); w.Write(8u);
        w.Write((ushort)2);
        Entrada(0x0112, 3, 1, 6);      // orientación
        Entrada(0x8825, 4, 1, 38);     // dónde está el bloque GPS
        w.Write(0u);
        w.Write((ushort)2);
        Entrada(1, 2, 2, 'N');         // latitud norte
        Entrada(2, 5, 3, 68);          // grados, minutos y segundos
        w.Write(0u);
        foreach (var n in new uint[] { 4, 1, 35, 1, 53, 1 }) w.Write(n);
        w.Write("MARCA-GPS-SECRETA"u8);
        var exif = "Exif\0\0"u8.ToArray().Concat(tiff.ToArray()).ToArray();
        var largo = exif.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(largo >> 8), (byte)largo, .. exif, .. jpeg.AsSpan(2), .. "<script>alert(1)</script>"u8];
    }

    private static async Task<HttpResponseMessage> SubirAsync(ClienteApi cliente, Guid id, byte[] contenido, string nombre = "foto.jpg", string tipo = "image/jpeg")
    {
        await cliente.PedirTokenCsrfAsync();
        var parte = new ByteArrayContent(contenido);
        parte.Headers.ContentType = new MediaTypeHeaderValue(tipo);
        var mensaje = new HttpRequestMessage(HttpMethod.Put, Ruta(id)) { Content = new MultipartFormDataContent { { parte, "archivo", nombre } } };
        mensaje.Headers.Add(ConfiguracionAntiforgery.NombreEncabezado, cliente.TokenCsrf);
        return await cliente.Http.SendAsync(mensaje);
    }

    private static async Task<string> SubirBienAsync(ClienteApi cliente, Guid id, byte[]? contenido = null)
    {
        var r = await SubirAsync(cliente, id, contenido ?? Imagen(SKEncodedImageFormat.Jpeg));
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return (await r.JsonAsync()).GetProperty("foto").GetString()!;
    }

    private string RutaEnDisco(string nombre) => Path.Combine(
        _fabrica.Services.GetRequiredService<IOptions<AlmacenOptions>>().Value.RutaEfectiva(_fabrica.Services.GetRequiredService<IHostEnvironment>()),
        "perfiles", nombre + ".webp");

    private Task<string?> FotoEnBaseAsync(Guid id) => Sembrador.EnScopeAsync(_fabrica, sp =>
        sp.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == id).Select(u => u.Foto).SingleAsync());

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task CualquierRolSubeSuFoto_YQuedaEnWebpDe256(SKEncodedImageFormat formato)
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var nombre = await SubirBienAsync(cliente, usuario.Id, Imagen(formato));

        var r = await cliente.GetAsync(Ruta(usuario.Id));
        r.StatusCode.ShouldBe(HttpStatusCode.OK);
        r.Content.Headers.ContentType!.ToString().ShouldBe("image/webp");
        r.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        r.Headers.CacheControl!.Private.ShouldBeTrue();
        r.Headers.CacheControl.NoStore.ShouldBeFalse();
        r.Headers.CacheControl.MaxAge.ShouldBe(TimeSpan.FromHours(1));
        using var foto = SKBitmap.Decode(await r.Content.ReadAsByteArrayAsync());
        (foto.Width, foto.Height).ShouldBe((256, 256));
        foto.GetPixel(40, 128).Red.ShouldBeGreaterThan((byte)200); // recortada al centro: las dos mitades siguen ahí
        foto.GetPixel(216, 128).Blue.ShouldBeGreaterThan((byte)200);

        (await (await cliente.GetAsync("/api/auth/me")).JsonAsync()).GetProperty("foto").GetString().ShouldBe(nombre);
    }

    [Fact]
    public async Task LaFotoConGps_SaleSinMetadatos_Derecha_YSinLoAgregadoAlFinal()
    {
        var original = JpegConGps();
        using (var codec = SKCodec.Create(new MemoryStream(original))) codec.EncodedOrigin.ShouldBe(SKEncodedOrigin.RightTop); // el EXIF se lee
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var nombre = await SubirBienAsync(cliente, usuario.Id, original);

        var guardada = await File.ReadAllBytesAsync(RutaEnDisco(nombre));
        var texto = Encoding.Latin1.GetString(guardada);
        foreach (var resto in new[] { "Exif", "EXIF", "XMP", "ICCP", "MARCA-GPS", "<script" }) texto.ShouldNotContain(resto);
        // Girada 90° a la derecha, la mitad izquierda (roja) queda arriba.
        using var foto = SKBitmap.Decode(guardada);
        foto.GetPixel(128, 40).Red.ShouldBeGreaterThan((byte)200);
        foto.GetPixel(128, 216).Blue.ShouldBeGreaterThan((byte)200);
    }

    [Theory]
    [InlineData("<html><script>alert(1)</script></html>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>")]
    [InlineData("GIF89a que no se admite")]
    [InlineData("%PDF-1.7 con nombre de foto")]
    [InlineData("RIFF....WAVEfmt ")]
    public async Task ExtensionFalsa_415_YNoGuardaNada(string contenido)
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        (await SubirAsync(cliente, usuario.Id, Encoding.ASCII.GetBytes(contenido))).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await FotoEnBaseAsync(usuario.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task MasDe2Mb_413_YJustoEnElTopeNo()
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var jpeg = Imagen(SKEncodedImageFormat.Jpeg);
        (await SubirAsync(cliente, usuario.Id, [.. jpeg, .. new byte[FotoPerfil.TamanoMaximoBytes + 1 - jpeg.Length]])).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await SubirAsync(cliente, usuario.Id, [.. jpeg, .. new byte[FotoPerfil.TamanoMaximoBytes - jpeg.Length]])).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ImagenEnorme_DañadaOVacia_422()
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var enorme = ImagenesQr.PngEnorme(20_000, 20_000); // 400 megapixeles en pocos KB
        var r = await SubirAsync(cliente, usuario.Id, enorme);
        r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await r.JsonAsync()).GetProperty("detail").GetString().ShouldBe("La imagen es demasiado grande.");
        (await SubirAsync(cliente, usuario.Id, [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8])).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await SubirAsync(cliente, usuario.Id, [])).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData(Roles.Consulta)]
    [InlineData(Roles.Administrador)]
    public async Task NadieSubeLaFotoDeOtro_403(string rol)
    {
        var (cliente, _) = await Sembrador.SesionAsync(_fabrica, rol);
        var otro = await Sembrador.CrearUsuarioAsync(_fabrica, Roles.Consulta);
        (await SubirAsync(cliente, otro.Id, Imagen(SKEncodedImageFormat.Jpeg))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await FotoEnBaseAsync(otro.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task SinSesion_401()
    {
        var (dueño, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        await SubirBienAsync(dueño, usuario.Id);
        using var anonimo = new ClienteApi(_fabrica);
        (await anonimo.GetAsync(Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SubirAsync(anonimo, usuario.Id, Imagen(SKEncodedImageFormat.Jpeg))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonimo.EnviarAsync(HttpMethod.Delete, Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Quitar_SoloElDueñoOUnAdministrador()
    {
        var (dueño, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var (revisor, _) = await Sembrador.SesionAsync(_fabrica, Roles.Revisor);
        var (admin, administrador) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var nombre = await SubirBienAsync(dueño, usuario.Id);

        (await revisor.EnviarAsync(HttpMethod.Delete, Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        File.Exists(RutaEnDisco(nombre)).ShouldBeTrue();
        (await admin.EnviarAsync(HttpMethod.Delete, Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        File.Exists(RutaEnDisco(nombre)).ShouldBeFalse();
        (await dueño.GetAsync(Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.EnviarAsync(HttpMethod.Delete, Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound); // ya no hay

        await SubirBienAsync(dueño, usuario.Id);
        (await dueño.EnviarAsync(HttpMethod.Delete, Ruta(usuario.Id))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var auditoria = await Sembrador.EnScopeAsync(_fabrica, sp => sp.GetRequiredService<AppDbContext>().Auditoria.AsNoTracking()
            .Where(a => a.EntidadId == usuario.Id.ToString() && a.Accion.StartsWith("FotoPerfil")).OrderBy(a => a.Id).ToListAsync());
        auditoria.Select(a => (a.Accion, a.UsuarioId)).ShouldBe([
            (AccionesAuditoria.FotoPerfilCambiada, usuario.Id), (AccionesAuditoria.FotoPerfilQuitada, administrador.Id),
            (AccionesAuditoria.FotoPerfilCambiada, usuario.Id), (AccionesAuditoria.FotoPerfilQuitada, usuario.Id)]);
        auditoria.ShouldAllBe(a => a.Detalle == null);
    }

    [Fact]
    public async Task AlCambiarla_ElNombreEsOtro_YLaAnteriorSeBorra()
    {
        var (cliente, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Consulta);
        var foto = Imagen(SKEncodedImageFormat.Jpeg);
        var primera = await SubirBienAsync(cliente, usuario.Id, foto);
        var segunda = await SubirBienAsync(cliente, usuario.Id, foto);
        segunda.ShouldNotBe(primera); // aleatorio, no sale del contenido ni del nombre original
        segunda.ShouldMatch("^[0-9a-f]{32}$");
        File.Exists(RutaEnDisco(primera)).ShouldBeFalse();
        File.Exists(RutaEnDisco(segunda)).ShouldBeTrue();
    }

    [Fact]
    public async Task LaListaDeUsuariosYLaAuditoriaTraenLaFoto()
    {
        var (admin, usuario) = await Sembrador.SesionAsync(_fabrica, Roles.Administrador);
        var nombre = await SubirBienAsync(admin, usuario.Id);
        var usuarios = await (await admin.GetAsync("/api/usuarios")).JsonAsync();
        usuarios.EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == usuario.Id).GetProperty("foto").GetString().ShouldBe(nombre);
        var registro = (await (await admin.GetAsync($"/api/auditoria?usuarioId={usuario.Id}&accion=FotoPerfilCambiada")).JsonAsync()).GetProperty("items")[0];
        registro.GetProperty("usuarioFoto").GetString().ShouldBe(nombre);
        registro.GetProperty("usuarioNombre").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task PasadoElLimiteDeSubidas_429()
    {
        await using var fabrica = new FabricaApi(postgres, "foto_limite", new() { ["LimitePeticiones:FotoPorUsuario"] = "2" });
        var (cliente, usuario) = await Sembrador.SesionAsync(fabrica, Roles.Consulta);
        for (var i = 0; i < 2; i++) (await SubirAsync(cliente, usuario.Id, [1])).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await SubirAsync(cliente, usuario.Id, [1])).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await cliente.GetAsync("/api/auth/me")).StatusCode.ShouldBe(HttpStatusCode.OK); // solo se frena la subida
    }
}
