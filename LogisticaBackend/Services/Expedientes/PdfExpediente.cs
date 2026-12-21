using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace LogisticaBackend.Services.Expedientes;

/// <summary>Miniatura de una foto de un soporte, ya reducida a JPEG.</summary>
public sealed record MiniaturaExpediente(int SoporteId, byte[] Jpeg);

/// <summary>
/// PDF del expediente con PDFsharp/MigraDoc (MIT, 6.2.4): datos del viaje, soportes aceptados,
/// totales por categoría, conciliación, alertas con su decisión, miniaturas de las fotos y, al pie
/// de cada página, el SHA-256 del JSON. Usa solo las fuentes incrustadas (FuentesExpediente).
/// </summary>
public static class PdfExpediente
{
    private static readonly CultureInfo Colombia = CultureInfo.GetCultureInfo("es-CO");

    public static byte[] Generar(DatosExpediente d, string sha256Json, IReadOnlyList<MiniaturaExpediente> miniaturas)
    {
        FuentesExpediente.Registrar();
        var documento = new Document();
        documento.Info.Title = $"Expediente del viaje {d.Viaje.Id}";
        documento.Info.Subject = $"SHA-256 del JSON: {sha256Json}";

        var normal = documento.Styles[StyleNames.Normal]!;
        normal.Font.Name = FuentesExpediente.Familia;
        normal.Font.Size = 9;
        var titulo = documento.Styles[StyleNames.Heading1]!;
        titulo.Font.Size = 15;
        titulo.Font.Bold = true;
        titulo.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        var subtitulo = documento.Styles[StyleNames.Heading2]!;
        subtitulo.Font.Size = 11;
        subtitulo.Font.Bold = true;
        subtitulo.ParagraphFormat.SpaceBefore = Unit.FromPoint(10);
        subtitulo.ParagraphFormat.SpaceAfter = Unit.FromPoint(4);

        var seccion = documento.AddSection();
        seccion.PageSetup = documento.DefaultPageSetup.Clone();
        seccion.PageSetup.PageFormat = PageFormat.Letter;
        seccion.PageSetup.LeftMargin = seccion.PageSetup.RightMargin = Unit.FromCentimeter(1.8);
        seccion.PageSetup.TopMargin = Unit.FromCentimeter(1.8);
        seccion.PageSetup.BottomMargin = Unit.FromCentimeter(2.2);

        var pie = seccion.Footers.Primary.AddParagraph();
        pie.Format.Font.Size = 7;
        pie.AddText($"SHA-256 del JSON del expediente: {sha256Json}  ·  Página ");
        pie.AddPageField();
        pie.AddText(" de ");
        pie.AddNumPagesField();

        seccion.AddParagraph($"Expediente del viaje #{d.Viaje.Id} (n.º {d.Numero})", StyleNames.Heading1);

        // Viaje y aprobación
        seccion.AddParagraph("Viaje", StyleNames.Heading2);
        var v = d.Viaje;
        Pares(seccion,
            ("Conductor", $"{v.Conductor.Codigo} · {v.Conductor.Nombre}"),
            ("Placa", v.Placa),
            ("Ruta", $"{v.Origen} → {v.Destino}"),
            ("Cliente", v.Cliente),
            ("Manifiesto", v.Manifiesto ?? "—"),
            ("Flete", Pesos(v.Flete)),
            ("Fechas", $"{Fecha(v.FechaInicio)} a {(v.FechaFin is { } f ? Fecha(f) : "—")}"),
            ("Modo de liquidación", v.ModoLiquidacion),
            ("Aprobado", $"{FechaHora(d.Aprobacion.AprobadoEn)} por {d.Aprobacion.AprobadoPorNombre ?? "—"}"),
            ("Semáforo al aprobar", d.Aprobacion.Semaforo),
            ("Justificación de la aprobación", d.Aprobacion.Justificacion ?? "—"),
            ("Saldo del viaje", Saldo(d.Aprobacion.SaldoViaje)));

        // Soportes aceptados
        seccion.AddParagraph("Soportes aceptados", StyleNames.Heading2);
        if (d.Soportes.Count == 0)
        {
            seccion.AddParagraph("Ninguno.");
        }
        else
        {
            var t = Tabla(seccion, [1.2, 2.6, 2.4, 4.4, 2.0, 2.2, 2.2]);
            Encabezado(t, "#", "Tipo", "Categoría", "Proveedor · factura", "Fecha", "Leído", "Aceptado");
            foreach (var s in d.Soportes)
            {
                Fila(t, s.Id.ToString(Colombia), s.Origen == nameof(Domain.Entities.OrigenSoporte.CargadoPorOficina)
                        ? $"{s.Tipo} (cargado por la oficina{(s.CanalRecepcion is { } canal ? " · " + Domain.Services.TextosCarga.NombreCanal(canal) : "")})"
                        : s.Tipo, s.Categoria,
                    string.Join(" · ", new[] { s.NombreProveedor, s.NitProveedor is null ? null : $"NIT {s.NitProveedor}", s.NumeroFactura }
                        .Where(x => !string.IsNullOrWhiteSpace(x))),
                    s.FechaFactura is { } ff ? Fecha(ff) : "—", s.ValorLeido is { } l ? Pesos(l) : "—", Pesos(s.ValorAceptado));
            }
        }

        // Traslados
        seccion.AddParagraph("Traslados", StyleNames.Heading2);
        var tt = Tabla(seccion, [3, 4, 4]);
        Encabezado(tt, "Fecha", "Medio", "Valor");
        foreach (var t in d.Traslados) Fila(tt, Fecha(t.Fecha), t.Medio, Pesos(t.Valor));

        // Conciliación
        seccion.AddParagraph("Totales por categoría y conciliación", StyleNames.Heading2);
        var tc = Tabla(seccion, [3.2, 2.6, 2.6, 2.4, 2.6, 2.6]);
        Encabezado(tc, "Categoría", "Declarado", "Soportado", "Por regla", "Justificado", "Diferencia");
        foreach (var c in d.Conciliacion.Categorias)
        {
            Fila(tc, c.Categoria, Pesos(c.Declarado), Pesos(c.Soportado), Pesos(c.PorRegla), Pesos(c.Justificado), Pesos(c.Diferencia));
        }
        var k = d.Conciliacion;
        Pares(seccion,
            ("Total declarado en la planilla", k.TotalGastosEscrito is { } e ? Pesos(e) : "—"),
            ("Soportes aceptados", Pesos(k.TotalSoportado)),
            ("Porcentaje por regla", Pesos(k.Porcentaje)),
            ("Justificado sin soporte", Pesos(k.TotalJustificado)),
            ("Calculado", Pesos(k.Calculado)),
            ("Traslados", Pesos(k.TotalTraslados)),
            ("Saldo del viaje calculado", Saldo(k.SaldoViajeCalculado)),
            ("Saldo nuevo declarado", k.SaldoNuevoDeclarado is { } sn ? Saldo(sn) : "—"));

        if (d.Justificaciones.Count > 0)
        {
            seccion.AddParagraph("Justificaciones sin soporte", StyleNames.Heading2);
            var tj = Tabla(seccion, [3, 3, 11]);
            Encabezado(tj, "Categoría", "Valor", "Texto");
            foreach (var j in d.Justificaciones) Fila(tj, j.Categoria, Pesos(j.Valor), j.Texto);
        }

        // Alertas
        seccion.AddParagraph("Alertas y decisiones", StyleNames.Heading2);
        if (d.Alertas.Count == 0)
        {
            seccion.AddParagraph("Ninguna.");
        }
        else
        {
            var ta = Tabla(seccion, [1.4, 1.9, 2.1, 7.0, 4.6]);
            Encabezado(ta, "Código", "Nivel", "Estado", "Detalle", "Decisión");
            foreach (var a in d.Alertas)
            {
                Fila(ta, a.Codigo, a.Nivel, a.Estado, a.Detalle,
                    a.DecididaEn is { } de ? $"{FechaHora(de)}: {a.Comentario}" : "—");
            }
        }

        // Miniaturas
        if (miniaturas.Count > 0)
        {
            seccion.AddParagraph("Fotos de los soportes", StyleNames.Heading2);
            foreach (var m in miniaturas)
            {
                var p = seccion.AddParagraph($"Soporte #{m.SoporteId}");
                p.Format.KeepWithNext = true;
                var imagen = seccion.AddImage("base64:" + Convert.ToBase64String(m.Jpeg));
                imagen.Width = Unit.FromCentimeter(5);
                imagen.LockAspectRatio = true;
            }
        }

        var renderizador = new PdfDocumentRenderer { Document = documento };
        renderizador.RenderDocument();
        using var salida = new MemoryStream();
        renderizador.PdfDocument.Save(salida, closeStream: false);
        return salida.ToArray();
    }

    private static Table Tabla(Section seccion, double[] anchosCm)
    {
        var t = seccion.AddTable();
        t.Borders.Width = 0.4;
        t.Borders.Color = Colors.Gray;
        t.Format.Font.Size = 8;
        foreach (var ancho in anchosCm) t.AddColumn(Unit.FromCentimeter(ancho));
        return t;
    }

    private static void Encabezado(Table t, params string[] textos)
    {
        var fila = t.AddRow();
        fila.HeadingFormat = true;
        fila.Format.Font.Bold = true;
        fila.Shading.Color = Colors.LightGray;
        for (var i = 0; i < textos.Length; i++) fila.Cells[i].AddParagraph(textos[i]);
    }

    private static void Fila(Table t, params string[] textos)
    {
        var fila = t.AddRow();
        for (var i = 0; i < textos.Length; i++) fila.Cells[i].AddParagraph(textos[i]);
    }

    private static void Pares(Section seccion, params (string Etiqueta, string Valor)[] pares)
    {
        var t = seccion.AddTable();
        t.AddColumn(Unit.FromCentimeter(5.5));
        t.AddColumn(Unit.FromCentimeter(11.5));
        foreach (var (etiqueta, valor) in pares)
        {
            var fila = t.AddRow();
            fila.Cells[0].AddParagraph(etiqueta).Format.Font.Bold = true;
            fila.Cells[1].AddParagraph(valor);
        }
    }

    private static string Pesos(decimal valor) => (valor < 0 ? "−$" : "$") + Math.Abs(valor).ToString("N0", Colombia);

    private static string Saldo(decimal saldo) => saldo switch
    {
        > 0m => $"{Pesos(saldo)} a favor del conductor",
        < 0m => $"{Pesos(-saldo)} a favor de la empresa",
        _ => "$0",
    };

    private static string Fecha(DateOnly fecha) => fecha.ToString("dd/MM/yyyy", Colombia);

    private static string FechaHora(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(Domain.Services.FechaNegocio.DesfaseColombia)
            .ToString("dd/MM/yyyy HH:mm", Colombia);
}
