using System.Globalization;
using LogisticaBackend.Domain.Entities;

namespace LogisticaBackend.SharePoint.Sincronizacion;

/// <summary>Textos que el backend publica en los elementos del conductor. Pesos colombianos, sin decimales.</summary>
public static class TextosConductor
{
    /// <summary>Aviso en el soporte que el conductor editó con el viaje ya aprobado (va en MotivoRechazo).</summary>
    public const string AvisoEdicionTrasAprobacion =
        "El viaje ya estaba aprobado: guardamos tus cambios como evidencia, pero no cambian lo aprobado. Si hace falta, la administración te contactará.";

    private static readonly CultureInfo Colombia = CultureInfo.GetCultureInfo("es-CO");

    public static string Pesos(decimal valor) => "$" + Math.Abs(valor).ToString("N0", Colombia);

    private static string Fecha(DateOnly fecha) => fecha.ToString("dd/MM/yyyy", Colombia);

    /// <summary>Positivo = la empresa le debe al conductor (la convención de la cuenta).</summary>
    public static string SaldoTexto(decimal saldo) => saldo switch
    {
        > 0m => $"La empresa te debe {Pesos(saldo)}",
        < 0m => $"Debes {Pesos(saldo)}",
        _ => "Estás a paz y salvo",
    };

    /// <summary>"02/11/2026 · $500.000 · Transferencia".</summary>
    public static string LineaTraslado(Traslado t) => $"{Fecha(t.Fecha)} · {Pesos(t.Valor)} · {t.Medio}";

    /// <summary>"28/11/2026 · Cierre de viaje · +$5.700 · saldo: La empresa te debe $5.700".</summary>
    public static string LineaMovimiento(MovimientoSaldo m)
    {
        var signo = m.Valor >= 0 ? "+" : "−";
        return $"{Fecha(m.FechaCorte)} · {NombreMovimiento(m.Tipo)} · {signo}{Pesos(m.Valor)} · saldo: {SaldoTexto(m.SaldoResultante)}";
    }

    public static string NombreMovimiento(TipoMovimientoSaldo tipo) => tipo switch
    {
        TipoMovimientoSaldo.Inicial => "Saldo inicial",
        TipoMovimientoSaldo.CierreViaje => "Cierre de viaje",
        TipoMovimientoSaldo.PagoEmpresa => "Pago de la empresa",
        TipoMovimientoSaldo.DescuentoNomina => "Descuento de nómina",
        TipoMovimientoSaldo.Ajuste => "Ajuste",
        _ => tipo.ToString(),
    };

    /// <summary>"PEAJE DE PRUEBA · NIT 800197268-4", lo que haya, o null.</summary>
    public static string? ProveedorLeido(Soporte s)
    {
        var nit = s.NitProveedor is null ? null : s.DvProveedor is null ? $"NIT {s.NitProveedor}" : $"NIT {s.NitProveedor}-{s.DvProveedor}";
        var partes = new[] { s.NombreProveedor, nit }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return partes.Count == 0 ? null : string.Join(" · ", partes);
    }


    /// <summary>Se agrega a la línea de un movimiento de un viaje que abrió la oficina.</summary>
    public const string MarcaViajeOficina = " · viaje de la oficina";

    /// <summary>"Viaje TST001 Medellín → Bogotá abierto por la oficina (en revisión)".</summary>
    public static string LineaViajeOficina(string placa, string origen, string destino, EstadoViaje estado) =>
        $"Viaje {placa} {origen} → {destino} abierto por la oficina" + (estado == EstadoViaje.EnRevision ? " (en revisión)" : "");

    /// <summary>"18/12/2026 · Cargado por la oficina · WhatsApp · $45.000 · Aceptado $45.000".</summary>
    public static string LineaSoporteOficina(Soporte s)
    {
        var fecha = s.FechaAproximada ?? DateOnly.FromDateTime(new DateTimeOffset(DateTime.SpecifyKind(s.CargadoEn ?? s.RecibidoEn, DateTimeKind.Utc))
            .ToOffset(Domain.Services.FechaNegocio.DesfaseColombia).DateTime);
        var estado = s.Estado switch
        {
            EstadoSoporte.Aceptado => $"Aceptado {Pesos(s.ValorAceptado ?? 0m)}",
            EstadoSoporte.Rechazado => s.MotivoRechazo is { Length: > 0 } m ? $"Rechazado: {m}" : "Rechazado",
            _ => "En revisión",
        };
        return $"{Fecha(fecha)} · {Domain.Services.TextosCarga.Etiqueta(s.CanalRecepcion)} · {Pesos(s.ValorConductor)} · {estado}";
    }

    public static string MensajeViaje(Viaje v) => v.Estado switch
    {
        EstadoViaje.Abierto => "Viaje abierto. Sube tus soportes y, al terminar, envía el viaje a revisión con la foto de la planilla.",
        EstadoViaje.EnRevision => "Tu viaje está en revisión por la administración.",
        EstadoViaje.Aprobado => v.SaldoViaje is { } s ? $"Viaje aprobado. Saldo del viaje: {SaldoTexto(s)}." : "Viaje aprobado.",
        EstadoViaje.Saldado => "Viaje saldado.",
        _ => v.Estado.ToString(),
    };
}
