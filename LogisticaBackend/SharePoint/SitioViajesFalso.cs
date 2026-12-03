using System.Globalization;

namespace LogisticaBackend.SharePoint;

/// <summary>
/// Sitio Viajes en memoria. Se registra con SharePoint:Habilitado = false (CI y desarrollo sin
/// tenant) y lo usan las pruebas para crear elementos "como" un conductor, editarlos, adjuntar
/// archivos, borrarlos y simular límites (429). Como en SharePoint, toda escritura (también la del
/// backend) cuenta como un cambio para el delta.
/// </summary>
public sealed class SitioViajesFalso : ISitioViajes
{
    /// <summary>Autor de los elementos que crea el backend (la app de Entra).</summary>
    public static readonly Guid IdAplicacion = Guid.Parse("00000000-0000-0000-0000-00000000a99a");

    private const string Prefijo = "falso://";

    private readonly object _candado = new();
    private readonly Dictionary<ListaSitio, Dictionary<int, ElementoFalso>> _listas =
        Enum.GetValues<ListaSitio>().ToDictionary(l => l, _ => new Dictionary<int, ElementoFalso>());
    private readonly Dictionary<ListaSitio, int> _siguienteId = Enum.GetValues<ListaSitio>().ToDictionary(l => l, _ => 1);
    private readonly List<(ListaSitio Lista, int Id, Dictionary<string, object?> Campos)> _escrituras = [];
    private readonly List<string> _llamadas = [];
    private long _version;
    private int _fallosPendientes;
    private string? _operacionQueFalla;
    private int _codigoFallo = 429;
    private int _llamadasAntesDeFallar;
    private DateTimeOffset _ultimoInstante = DateTimeOffset.MinValue;

    /// <summary>Elementos por página en el delta (pequeño en las pruebas para tener varias páginas).</summary>
    public int TamanoPagina { get; set; } = 200;

    private sealed class ElementoFalso
    {
        public required int Id { get; init; }
        public required Guid CreadoPor { get; init; }
        public required DateTimeOffset CreadoEn { get; init; }
        public DateTimeOffset ModificadoEn { get; set; }
        public Guid? ModificadoPor { get; set; }
        public Dictionary<string, object?> Campos { get; set; } = new(StringComparer.Ordinal);
        // Lista y no diccionario: así se puede simular un nombre repetido (SharePoint no debería permitirlo).
        public List<(string Nombre, byte[] Contenido)> Adjuntos { get; } = [];
        public List<VersionSp> Versiones { get; } = [];
        public bool Eliminado { get; set; }
        public long Version { get; set; }
    }

    // ---------- Lo que hace el conductor (solo pruebas) ----------

    /// <summary>Crea un elemento como si lo hubiera creado <paramref name="usuario"/> desde la app.</summary>
    public int CrearComo(Guid usuario, ListaSitio lista, IReadOnlyDictionary<string, object?> campos)
    {
        lock (_candado)
        {
            var id = _siguienteId[lista]++;
            var ahora = Instante();
            var elemento = new ElementoFalso
            {
                Id = id, CreadoPor = usuario, CreadoEn = ahora, ModificadoEn = ahora, ModificadoPor = usuario,
                Campos = Normalizar(campos), Version = ++_version,
            };
            // Como la columna de SharePoint: Listo es No por defecto.
            if (lista == ListaSitio.Soportes) elemento.Campos.TryAdd(CamposSp.Listo, false);
            elemento.Versiones.Add(new VersionSp("1.0", ahora, usuario == IdAplicacion ? null : usuario));
            _listas[lista][id] = elemento;
            return id;
        }
    }

    /// <summary>
    /// Edita campos de un elemento existente (como el conductor desde la app). Por defecto lo edita
    /// quien lo creó; <paramref name="usuario"/> simula a otra persona.
    /// </summary>
    public void EditarComo(ListaSitio lista, int id, IReadOnlyDictionary<string, object?> campos, Guid? usuario = null)
    {
        lock (_candado)
        {
            var e = Obtener(lista, id);
            foreach (var (k, v) in Normalizar(campos)) e.Campos[k] = v;
            Tocar(e, usuario ?? e.CreadoPor);
        }
    }

    public void Adjuntar(ListaSitio lista, int id, string nombre, byte[] contenido, Guid? usuario = null)
    {
        lock (_candado)
        {
            var e = Obtener(lista, id);
            e.Adjuntos.RemoveAll(a => string.Equals(a.Nombre, nombre, StringComparison.OrdinalIgnoreCase));
            e.Adjuntos.Add((nombre, contenido.ToArray()));
            Tocar(e, usuario ?? e.CreadoPor);
        }
    }

    /// <summary>Deja el sitio vacío, como recién creado (entorno E2E, al reiniciar la base).</summary>
    public void Reiniciar()
    {
        lock (_candado)
        {
            foreach (var lista in _listas.Values) lista.Clear();
            foreach (var lista in Enum.GetValues<ListaSitio>()) _siguienteId[lista] = 1;
            _escrituras.Clear();
            _llamadas.Clear();
            _version = 0;
            _fallosPendientes = 0;
            _operacionQueFalla = null;
            _codigoFallo = 429;
            _llamadasAntesDeFallar = 0;
            TamanoPagina = 200;
        }
    }

    /// <summary>Agrega un adjunto aunque ya exista otro con el mismo nombre (anomalía que la ingesta debe rechazar).</summary>
    public void AdjuntarConNombreRepetido(ListaSitio lista, int id, string nombre, byte[] contenido)
    {
        lock (_candado)
        {
            var e = Obtener(lista, id);
            e.Adjuntos.Add((nombre, contenido.ToArray()));
            Tocar(e, e.CreadoPor);
        }
    }

    public void QuitarAdjunto(ListaSitio lista, int id, string nombre)
    {
        lock (_candado)
        {
            var e = Obtener(lista, id);
            e.Adjuntos.RemoveAll(a => string.Equals(a.Nombre, nombre, StringComparison.OrdinalIgnoreCase));
            Tocar(e, e.CreadoPor);
        }
    }

    /// <summary>Borra el elemento (el conductor no debería poder; sirve para probar la alerta).</summary>
    public void Eliminar(ListaSitio lista, int id)
    {
        lock (_candado)
        {
            var e = Obtener(lista, id);
            e.Eliminado = true;
            Tocar(e, e.CreadoPor);
        }
    }

    /// <summary>
    /// Las próximas <paramref name="veces"/> llamadas (o solo las de <paramref name="operacion"/>,
    /// por ejemplo "LeerCambios") fallan como si SharePoint hubiera respondido <paramref name="codigoHttp"/>
    /// después de agotar los reintentos.
    /// </summary>
    /// <param name="despuesDe">Llamadas de esa operación que todavía responden bien antes de fallar (p. ej. 1 = falla la segunda página).</param>
    public void FallarProximas(int veces, string? operacion = null, int codigoHttp = 429, int despuesDe = 0)
    {
        lock (_candado)
        {
            _fallosPendientes = veces;
            _operacionQueFalla = operacion;
            _codigoFallo = codigoHttp;
            _llamadasAntesDeFallar = despuesDe;
        }
    }

    // ---------- Consultas para las aserciones (solo pruebas) ----------

    public IReadOnlyDictionary<string, object?> Campos(ListaSitio lista, int id)
    {
        lock (_candado) return new Dictionary<string, object?>(Obtener(lista, id).Campos);
    }

    public Guid Autor(ListaSitio lista, int id)
    {
        lock (_candado) return Obtener(lista, id).CreadoPor;
    }

    /// <summary>Escrituras del backend (ActualizarCampos y CrearPlaca), en orden.</summary>
    public IReadOnlyList<(ListaSitio Lista, int Id, IReadOnlyDictionary<string, object?> Campos)> Escrituras
    {
        get { lock (_candado) return _escrituras.Select(x => (x.Lista, x.Id, (IReadOnlyDictionary<string, object?>)x.Campos)).ToList(); }
    }

    /// <summary>Nombres de las operaciones llamadas por el backend, en orden.</summary>
    public IReadOnlyList<string> Llamadas
    {
        get { lock (_candado) return _llamadas.ToList(); }
    }

    // ---------- ISitioViajes ----------

    public Task<PaginaCambios> LeerCambiosAsync(ListaSitio lista, string? enlace, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("LeerCambios");
            long desde, hasta;
            int salto;
            if (enlace is null)
            {
                (desde, hasta, salto) = (0, _version, 0);
            }
            else if (!TryLeerEnlace(enlace, lista, out desde, out hasta, out salto))
            {
                throw new SitioViajesException($"Enlace de cambios no válido para {lista}.", 400);
            }
            if (hasta < 0) hasta = _version;

            // Una "foto" de los cambios entre desde y hasta; lo posterior queda para el siguiente delta.
            var cambiados = _listas[lista].Values
                .Where(e => e.Version > desde && e.Version <= hasta)
                .OrderBy(e => e.Version)
                .ToList();
            var pagina = cambiados.Skip(salto).Take(TamanoPagina).Select(AElemento).ToList();
            var fin = salto + pagina.Count >= cambiados.Count;
            return Task.FromResult(new PaginaCambios(
                pagina,
                fin ? null : $"{Prefijo}{lista}/delta?desde={desde}&hasta={hasta}&salto={salto + pagina.Count}",
                fin ? $"{Prefijo}{lista}/delta?desde={hasta}" : null));
        }
    }

    public Task<ElementoSp?> LeerElementoAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("LeerElemento");
            return Task.FromResult(_listas[lista].TryGetValue(id, out var e) && !e.Eliminado ? AElemento(e) : null);
        }
    }

    public Task<IReadOnlyList<AdjuntoSp>> ListarAdjuntosAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("ListarAdjuntos");
            return Task.FromResult<IReadOnlyList<AdjuntoSp>>(ObtenerVigente(lista, id).Adjuntos
                .Select(a => a.Nombre).Order(StringComparer.Ordinal).Select(n => new AdjuntoSp(n)).ToList());
        }
    }

    public Task<IReadOnlyList<VersionSp>> ListarVersionesAsync(ListaSitio lista, int id, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("ListarVersiones");
            // Como Graph: la más reciente primero.
            return Task.FromResult<IReadOnlyList<VersionSp>>(ObtenerVigente(lista, id).Versiones.AsEnumerable().Reverse().ToList());
        }
    }

    public Task<Stream> DescargarAdjuntoAsync(ListaSitio lista, int id, string nombreAdjunto, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("DescargarAdjunto");
            var adjunto = ObtenerVigente(lista, id).Adjuntos
                .FirstOrDefault(a => string.Equals(a.Nombre, nombreAdjunto, StringComparison.OrdinalIgnoreCase));
            if (adjunto.Contenido is null)
            {
                throw new SitioViajesException("Adjunto no encontrado.", 404);
            }
            return Task.FromResult<Stream>(new MemoryStream(adjunto.Contenido, writable: false));
        }
    }

    public Task ActualizarCamposAsync(ListaSitio lista, int id, IReadOnlyDictionary<string, object?> campos, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("ActualizarCampos");
            var e = ObtenerVigente(lista, id);
            var normalizados = Normalizar(campos);
            foreach (var (k, v) in normalizados) e.Campos[k] = v;
            Tocar(e, modificadoPor: null); // escritura de la aplicación
            _escrituras.Add((lista, id, normalizados));
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyDictionary<string, int>> ListarPlacasAsync(CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("ListarPlacas");
            var placas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _listas[ListaSitio.Placas].Values.Where(e => !e.Eliminado).OrderBy(e => e.Id))
            {
                if (MapeoSharePoint.Texto(e.Campos, CamposSp.Titulo) is { } placa) placas.TryAdd(placa, e.Id);
            }
            return Task.FromResult<IReadOnlyDictionary<string, int>>(placas);
        }
    }

    public Task<int> CrearPlacaAsync(string placa, CancellationToken cancellationToken = default)
    {
        lock (_candado)
        {
            Registrar("CrearPlaca");
            var campos = new Dictionary<string, object?> { [CamposSp.Titulo] = placa };
            var id = CrearComo(IdAplicacion, ListaSitio.Placas, campos);
            _escrituras.Add((ListaSitio.Placas, id, campos));
            return Task.FromResult(id);
        }
    }

    // ---------- Internos ----------

    private void Registrar(string operacion)
    {
        _llamadas.Add(operacion);
        if (_fallosPendientes > 0 && (_operacionQueFalla is null || _operacionQueFalla == operacion))
        {
            if (_llamadasAntesDeFallar > 0)
            {
                _llamadasAntesDeFallar--;
                return;
            }
            _fallosPendientes--;
            throw new SitioViajesException($"SharePoint respondió {_codigoFallo} (falso).", _codigoFallo);
        }
    }

    private ElementoFalso Obtener(ListaSitio lista, int id) =>
        _listas[lista].TryGetValue(id, out var e) ? e : throw new SitioViajesException($"No existe el elemento {id} en {lista}.", 404);

    private ElementoFalso ObtenerVigente(ListaSitio lista, int id)
    {
        var e = Obtener(lista, id);
        return e.Eliminado ? throw new SitioViajesException($"No existe el elemento {id} en {lista}.", 404) : e;
    }

    private void Tocar(ElementoFalso e, Guid? modificadoPor)
    {
        e.ModificadoEn = Instante();
        e.ModificadoPor = modificadoPor;
        e.Version = ++_version;
        e.Versiones.Add(new VersionSp($"{e.Versiones.Count + 1}.0", e.ModificadoEn, modificadoPor));
    }

    /// <summary>Hora en milisegundos enteros y siempre creciente (dos cambios seguidos nunca empatan).</summary>
    private DateTimeOffset Instante()
    {
        var ahora = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _ultimoInstante = ahora > _ultimoInstante ? ahora : _ultimoInstante.AddMilliseconds(1);
        return _ultimoInstante;
    }

    private static ElementoSp AElemento(ElementoFalso e) => new(
        e.Id, e.CreadoPor, e.CreadoEn, e.ModificadoEn, e.Eliminado,
        e.Eliminado ? new Dictionary<string, object?>() : new Dictionary<string, object?>(e.Campos),
        e.ModificadoPor);

    /// <summary>Guarda los valores como los devolvería Graph ya normalizados (decimal, string, bool, null).</summary>
    private static Dictionary<string, object?> Normalizar(IReadOnlyDictionary<string, object?> campos) =>
        campos.ToDictionary(c => c.Key, c => MapeoSharePoint.Valor(c.Value), StringComparer.Ordinal);

    private static bool TryLeerEnlace(string enlace, ListaSitio lista, out long desde, out long hasta, out int salto)
    {
        desde = hasta = 0;
        salto = 0;
        var inicio = $"{Prefijo}{lista}/delta?";
        if (!enlace.StartsWith(inicio, StringComparison.Ordinal)) return false;
        var partes = enlace[inicio.Length..].Split('&')
            .Select(p => p.Split('='))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => p[1]);
        if (!partes.TryGetValue("desde", out var d) || !long.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out desde)) return false;
        // Sin "hasta" es un deltaLink: la foto se toma ahora (-1) y queda fija en las páginas siguientes.
        hasta = partes.TryGetValue("hasta", out var h) && long.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var hv) ? hv : -1;
        salto = partes.TryGetValue("salto", out var s) && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var sv) ? sv : 0;
        return true;
    }
}
