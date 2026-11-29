using LogisticaBackend.DTOs;
using LogisticaBackend.Domain.Entities;
using LogisticaBackend.Domain.Services;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <summary>
/// Arma la planilla en borrador (EstadoRevision.Pendiente) de un viaje enviado a revisión desde la
/// app, con lo que leyó el lector de planillas. Lo que el OCR no trae se completa con los datos del
/// viaje. Placa y conductor salen siempre del viaje. La administración la revisa en el panel y
/// queda aprobada al aprobar el viaje.
/// </summary>
public static class PlanillaDesdeApp
{
    public static PlanillaViaje Crear(PlanillaOcrDataDto ocr, Viaje viaje, string placa, string nombreConductor,
        decimal saldoAnterior, int maximoRenglones, DateTime ahoraUtc)
    {
        var fechaInicial = ocr.FechaInicial ?? viaje.FechaInicio;
        var fechaFinal = ocr.FechaFinal ?? viaje.FechaFin ?? fechaInicial;
        if (fechaFinal < fechaInicial) fechaFinal = fechaInicial;

        var gastos = (ocr.DetalleGastos ?? []).Where(g => g.Valor >= 0).Take(maximoRenglones).ToList();
        var flete = CalculadoraLiquidacion.Redondear(ocr.Flete > 0 ? ocr.Flete : viaje.Flete);
        var anticipo = CalculadoraLiquidacion.Redondear(ocr.Anticipo > 0 ? ocr.Anticipo : viaje.AnticipoDeclarado ?? 0m);
        var calculo = CalculadoraLiquidacion.Calcular(flete, anticipo, gastos.Select(g => g.Valor), saldoAnterior);

        return new PlanillaViaje
        {
            ViajeId = viaje.Id,
            Placa = placa,
            Conductor = string.Join(' ', nombreConductor.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToUpperInvariant(),
            Origen = Recortar(ocr.Origen, 100) ?? viaje.Origen,
            Destino = Recortar(ocr.Destino, 100) ?? viaje.Destino,
            FechaInicial = fechaInicial,
            FechaFinal = fechaFinal,
            Manifiesto = Recortar(ocr.Manifiesto, 50) ?? viaje.Manifiesto,
            // La empresa del OCR suele venir con ruido; se deja vacía para que la complete quien revisa.
            EmpresaTransportadora = null,
            Flete = flete,
            Anticipo = anticipo,
            SaldoAnterior = CalculadoraLiquidacion.Redondear(saldoAnterior),
            TotalGastos = calculo.TotalGastos,
            SaldoViaje = calculo.SaldoViaje,
            SaldoTotal = calculo.SaldoTotal,
            TieneDiferencias = false,
            EstadoRevision = EstadoRevision.Pendiente,
            JsonOcrCrudo = JsonOcrCrudo.Sanear(ocr.JsonOcrCrudo).Json,
            CreadoPorUsuarioId = null,
            RevisadoPorUsuarioId = null,
            CreadoEn = ahoraUtc,
            ActualizadoEn = ahoraUtc,
            Gastos = gastos.Select((g, i) => new GastoDetalle
            {
                Concepto = Recortar(g.Concepto, 150) ?? "SIN CONCEPTO",
                ConceptoCanonico = ConceptoNormalizer.CategoriasCanonicas.Contains(g.CategoriaPropuesta)
                    ? g.CategoriaPropuesta
                    : ConceptoNormalizer.Normalizar(g.Concepto),
                Etiqueta = Recortar(g.Etiqueta, 60),
                Descripcion = Recortar(g.Descripcion, 200),
                Valor = CalculadoraLiquidacion.Redondear(g.Valor),
                Orden = i + 1,
            }).ToList(),
        };
    }

    /// <summary>Texto recortado a la longitud de la columna; null si está vacío.</summary>
    public static string? Recortar(string? texto, int maximo)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        var t = texto.Trim();
        return t.Length <= maximo ? t : t[..maximo].TrimEnd();
    }
}
