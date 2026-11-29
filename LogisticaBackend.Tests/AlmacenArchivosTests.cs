using System.Security.Cryptography;
using LogisticaBackend.Configuration;
using LogisticaBackend.Interfaces;
using LogisticaBackend.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace LogisticaBackend.Tests;

/// <summary>Bloque 3 de la fase 2: almacén de archivos en disco y detección del tipo por los bytes iniciales.</summary>
public sealed class AlmacenArchivosTests : IDisposable
{
    private readonly string _raiz = Path.Combine(Path.GetTempPath(), "lm-almacen-unit", Guid.NewGuid().ToString("N"));
    private readonly AlmacenArchivosDisco _almacen;

    public AlmacenArchivosTests() => _almacen = new AlmacenArchivosDisco(_raiz, 1024 * 1024);

    public void Dispose()
    {
        if (Directory.Exists(_raiz)) Directory.Delete(_raiz, recursive: true);
    }

    private static byte[] Jpeg(int relleno = 100, byte semilla = 1)
    {
        var bytes = new byte[3 + relleno];
        bytes[0] = 0xFF; bytes[1] = 0xD8; bytes[2] = 0xFF;
        for (var i = 3; i < bytes.Length; i++) bytes[i] = (byte)(i * semilla);
        return bytes;
    }

    private static byte[] Heic(string marca) =>
        [0x00, 0x00, 0x00, 0x18, .."ftyp"u8, .. System.Text.Encoding.ASCII.GetBytes(marca), 0x00, 0x00, 0x00, 0x00];

    [Fact]
    public async Task Guardar_EscribeEnRutaPorHashYDevuelveSha256()
    {
        var bytes = Jpeg();
        var r = await _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes));

        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        r.Sha256.ShouldBe(sha);
        r.RutaRelativa.ShouldBe($"C01/42/{sha}.jpg");
        r.ContentType.ShouldBe("image/jpeg");
        r.TamanoBytes.ShouldBe(bytes.Length);
        r.YaExistia.ShouldBeFalse();
        (await File.ReadAllBytesAsync(Path.Combine(_raiz, "C01", "42", $"{sha}.jpg"))).ShouldBe(bytes);

        await using var leido = _almacen.Abrir(r.RutaRelativa);
        using var copia = new MemoryStream();
        await leido.CopyToAsync(copia);
        copia.ToArray().ShouldBe(bytes);
    }

    [Fact]
    public async Task Guardar_MismoContenido_NoSobrescribe()
    {
        var bytes = Jpeg();
        var primero = await _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes));
        var ruta = Path.Combine(_raiz, primero.RutaRelativa);
        var fecha = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(ruta, fecha);

        var segundo = await _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes));

        segundo.YaExistia.ShouldBeTrue();
        segundo.RutaRelativa.ShouldBe(primero.RutaRelativa);
        File.GetLastWriteTimeUtc(ruta).ShouldBe(fecha);
    }

    [Fact]
    public async Task Guardar_ArchivoExistenteAlterado_NoLoSobrescribeYFalla()
    {
        var bytes = Jpeg();
        var r = await _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes));
        var ruta = Path.Combine(_raiz, r.RutaRelativa);
        await File.WriteAllBytesAsync(ruta, [1, 2, 3]);

        await Should.ThrowAsync<InvalidOperationException>(() => _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes)));
        (await File.ReadAllBytesAsync(ruta)).ShouldBe(new byte[] { 1, 2, 3 });
    }

    [Theory]
    [InlineData(new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00 })] // ejecutable de Windows
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67, 0x3E, 0x3C, 0x2F, 0x73, 0x76, 0x67, 0x3E, 0x0A })] // <svg></svg>
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00 })] // GIF
    public async Task Guardar_TipoNoPermitido_Rechaza(byte[] bytes)
    {
        await Should.ThrowAsync<ArchivoNoPermitidoException>(() => _almacen.GuardarAsync("C01", 42, new MemoryStream(bytes)));
        Directory.Exists(_raiz).ShouldBeFalse(); // no dejó nada en disco
    }

    [Fact]
    public async Task Guardar_Vacio_Rechaza() =>
        await Should.ThrowAsync<ArchivoNoPermitidoException>(() => _almacen.GuardarAsync("C01", 42, new MemoryStream()));

    [Fact]
    public async Task Guardar_SuperaElTope_Rechaza()
    {
        var almacen = new AlmacenArchivosDisco(_raiz, 1000);
        await Should.ThrowAsync<ArchivoNoPermitidoException>(() => almacen.GuardarAsync("C01", 42, new MemoryStream(Jpeg(1000))));
    }

    [Fact]
    public async Task Guardar_ExactamenteEnElTope_Acepta()
    {
        var almacen = new AlmacenArchivosDisco(_raiz, 1000);
        (await almacen.GuardarAsync("C01", 42, new MemoryStream(Jpeg(997)))).TamanoBytes.ShouldBe(1000);
    }

    [Theory]
    [InlineData("../C01")]
    [InlineData("C01/..")]
    [InlineData("c01")]
    [InlineData("")]
    public async Task Guardar_CodigoNoValido_Rechaza(string codigo) =>
        await Should.ThrowAsync<ArgumentException>(() => _almacen.GuardarAsync(codigo, 42, new MemoryStream(Jpeg())));

    [Theory]
    [InlineData("../secreto.txt")]
    [InlineData("C01/42/../../x.jpg")]
    [InlineData("/etc/passwd")]
    public void Abrir_RutaNoValida_Rechaza(string ruta) =>
        Should.Throw<ArgumentException>(() => _almacen.Abrir(ruta));

    [Fact]
    public void Detector_ReconoceLosCuatroTipos()
    {
        DetectorTipoArchivo.Detectar(Jpeg()).ShouldBe(DetectorTipoArchivo.Jpeg);
        DetectorTipoArchivo.Detectar([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]).ShouldBe(DetectorTipoArchivo.Png);
        DetectorTipoArchivo.Detectar("%PDF-1.7\n%..."u8).ShouldBe(DetectorTipoArchivo.Pdf);
        DetectorTipoArchivo.Detectar(Heic("heic")).ShouldBe(DetectorTipoArchivo.Heic);
        DetectorTipoArchivo.Detectar(Heic("mif1")).ShouldBe(DetectorTipoArchivo.Heic);
    }

    [Fact]
    public void Detector_IgnoraContenedoresQueNoSonHeif() =>
        DetectorTipoArchivo.Detectar(Heic("isom")).ShouldBeNull(); // un MP4 también usa "ftyp"

    [Fact]
    public void Opciones_RutaDentroDeLaApp_Falla()
    {
        var entorno = new EntornoFalso("Development", _raiz);
        var opciones = new AlmacenOptions { Ruta = Path.Combine(_raiz, "almacen") };
        Should.Throw<InvalidOperationException>(() => opciones.RutaEfectiva(entorno));
    }

    [Fact]
    public void Opciones_SinRutaEnProduction_Falla() =>
        Should.Throw<InvalidOperationException>(() => new AlmacenOptions().RutaEfectiva(new EntornoFalso("Production", _raiz)));

    [Fact]
    public void Opciones_SinRutaFueraDeProduction_UsaLaRutaPorDefecto() =>
        new AlmacenOptions().RutaEfectiva(new EntornoFalso("Development", _raiz)).ShouldBe(Path.GetFullPath(AlmacenOptions.RutaPorDefecto()));

    private sealed class EntornoFalso(string nombre, string raiz) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "LogisticaBackend";
        public string ContentRootPath { get; set; } = raiz;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
