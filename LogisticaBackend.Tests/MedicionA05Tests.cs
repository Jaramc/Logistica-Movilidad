using System.Globalization;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;
using LogisticaBackend.Services.LecturaSoportes;
using Shouldly;
using SkiaSharp;
using Xunit.Abstractions;

namespace LogisticaBackend.Tests;

/// <summary>
/// H15: medición con 20 tiquetes generados de la misma plantilla (la misma caseta), cada uno con su
/// número, valor y fecha. Muchos pares quedan bajo el umbral del dHash; con la regla nueva ninguno es rojo.
/// </summary>
public class MedicionA05Tests(ITestOutputHelper salida)
{
    private const int Umbral = 6; // Alertas:DistanciaPHash por defecto

    private sealed record Tiquete(int Numero, decimal Valor, DateOnly Fecha);

    /// <summary>La plantilla de la caseta: encabezado, logo y renglones fijos; solo cambian número, valor y fecha.</summary>
    private static byte[] Foto(Tiquete t)
    {
        using var bmp = new SKBitmap(600, 900);
        using (var lienzo = new SKCanvas(bmp))
        {
            lienzo.Clear(SKColors.White);
            using var pincel = new SKPaint { IsAntialias = true, Color = SKColors.Black };
            using var gris = new SKPaint { IsAntialias = true, Color = new SKColor(90, 90, 90) };
            lienzo.DrawRect(40, 40, 520, 120, gris);                // logo de la concesión
            using var fuente = new SKFont(SKTypeface.Default, 30);
            using var grande = new SKFont(SKTypeface.Default, 44);
            lienzo.DrawText("PEAJE DE PRUEBA", 60, 220, SKTextAlign.Left, fuente, pincel);
            lienzo.DrawText("NIT 800.000.000-1", 60, 270, SKTextAlign.Left, fuente, pincel);
            lienzo.DrawText("CATEGORIA III", 60, 320, SKTextAlign.Left, fuente, pincel);
            lienzo.DrawText($"TIQUETE No. T-{t.Numero:0000}", 60, 400, SKTextAlign.Left, fuente, pincel);
            lienzo.DrawText($"FECHA {t.Fecha:yyyy-MM-dd} 0{t.Numero % 10}:1{t.Numero % 6}", 60, 450, SKTextAlign.Left, fuente, pincel);
            lienzo.DrawText($"VALOR $ {t.Valor.ToString("N0", CultureInfo.GetCultureInfo("es-CO"))}", 60, 540, SKTextAlign.Left, grande, pincel);
            for (var y = 620; y < 860; y += 40) lienzo.DrawRect(60, y, 480, 6, gris); // pie fijo
        }
        using var imagen = SKImage.FromBitmap(bmp);
        using var datos = imagen.Encode(SKEncodedImageFormat.Jpeg, 85);
        return datos.ToArray();
    }

    [Fact]
    public void VeinteTiquetesDeLaMismaCaseta_MuchosParecidosYNingunoRojo()
    {
        var azar = new Random(15);
        var valores = new[] { 11_200m, 18_700m, 23_900m, 31_400m };
        var tiquetes = Enumerable.Range(1, 20)
            .Select(i => new Tiquete(1000 + i * 37, valores[azar.Next(valores.Length)], new DateOnly(2026, 11, 1).AddDays(azar.Next(0, 10))))
            .ToList();
        var hashes = tiquetes.Select(t => HashPerceptual.Calcular(Foto(t))!.Value).ToList();

        int pares = 0, bajoUmbral = 0, rojas = 0, amarillas = 0;
        for (var i = 0; i < tiquetes.Count; i++)
        for (var j = i + 1; j < tiquetes.Count; j++)
        {
            pares++;
            if (HashPerceptual.Distancia(hashes[i], hashes[j]) > Umbral) continue;
            bajoUmbral++;
            var a = tiquetes[i];
            var b = tiquetes[j];
            var nivel = MotorAlertas.NivelA05(b.Valor, b.Fecha, $"T-{b.Numero:0000}", new FotoParecida(i, 1, a.Valor, a.Fecha, $"T-{a.Numero:0000}"));
            if (nivel == NivelAlerta.Roja) rojas++;
            if (nivel == NivelAlerta.Amarilla) amarillas++;
        }

        salida.WriteLine($"{pares} pares; {bajoUmbral} bajo el umbral de {Umbral} bits; rojas: {rojas}; amarillas: {amarillas}.");
        // Sin el número (el lector no lo trae): solo cuentan valor y fecha.
        var rojasSinNumero = 0;
        for (var i = 0; i < tiquetes.Count; i++)
        for (var j = i + 1; j < tiquetes.Count; j++)
        {
            if (HashPerceptual.Distancia(hashes[i], hashes[j]) > Umbral) continue;
            var (a, b) = (tiquetes[i], tiquetes[j]);
            if (MotorAlertas.NivelA05(b.Valor, b.Fecha, null, new FotoParecida(i, 1, a.Valor, a.Fecha)) == NivelAlerta.Roja) rojasSinNumero++;
        }
        salida.WriteLine($"Sin número leído: {rojasSinNumero} rojas (mismo valor y fecha en tiquetes distintos).");

        bajoUmbral.ShouldBeGreaterThan(0, "La plantilla debería dar pares bajo el umbral: es lo que mide H15.");
        rojas.ShouldBe(0);
    }
}
