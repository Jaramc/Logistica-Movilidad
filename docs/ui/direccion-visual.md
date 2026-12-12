# Dirección visual del panel

El panel se usa todos los días para revisar plata. Primero claridad, después movimiento: una animación solo
existe si explica un cambio (algo se abrió, se guardó, cambió de color). Ninguna hace esperar.

Los valores viven como tokens de Tailwind v4 en `@theme`, en [`index.css`](../../LogisticaFrontend/src/index.css).
Se cambian ahí, no en cada pantalla.

## Color

| Token | Valor | Uso |
|---|---|---|
| `marca` | blue-600 (el azul que ya existía) | Acción principal, pestaña y menú activos, foco |
| `marca-fuerte` / `marca-suave` | blue-700 / blue-50 | Hover de la acción principal / fondo de íconos y fila señalada |
| `barra` | slate-900 | Menú superior y avisos |
| `fondo` / `superficie` / `borde` | slate-50 / blanco / slate-200 | Página / tarjetas y tablas / líneas |
| `texto` / `texto-suave` | slate-800 / slate-600 | Texto / ayudas y encabezados de tabla |
| `exito` / `peligro` | emerald-700 / rose-700 | Aceptar / rechazar, desactivar, quitar |

Todo texto cumple contraste AA (4,5 a 1), comprobado con axe en los E2E. El texto atenuado no baja de
`texto-suave`. El color nunca va solo: el semáforo y los estados llevan siempre su palabra.

## Forma, sombra y espacio

- **Radios:** `rounded-control` (10 px) en botones, campos y pestañas; `rounded-tarjeta` (14 px) en tarjetas y
  tablas; redondo completo en estados, avisos y avatares.
- **Sombras:** `shadow-tarjeta` en reposo; `shadow-elevada` en tarjetas con acciones al señalarlas y en avisos.
- **Espacio:** la escala de 4 px de Tailwind. 8 px entre botones, 12 entre campos, 16 a 20 dentro de una
  tarjeta, 24 entre secciones. Un botón de formulario mide 44 px de alto; uno de tabla, 36.

## Tipografía

Plus Jakarta Sans para todo y JetBrains Mono para plata, placas, cédulas y códigos. Las dos se sirven desde la
app. Título de pantalla 24 px negrita; texto y tablas 14 px; etiquetas y ayudas 12 px.

## Movimiento

| Qué | Cómo | Duración |
|---|---|---|
| Hover y foco (botones, filas, tarjetas, menú, íconos) | Cambio de color, borde o sombra | 180 ms |
| Abrir paneles y formularios, cambiar de pestaña | `animate-aparecer`: sube 6 px y aparece | 200 ms |
| Cerrarlos, quitar una fila | `animate-salir`, con el panel ya inactivo | 150 ms |
| Cambia el semáforo o un estado; entra el chulo de un aviso | `animate-cambio`: un golpe corto | 250 ms |
| Cambia un total | `<Contador>` recorre los valores intermedios y termina en el exacto | 400 ms |
| Carga | `animate-esqueleto`; espera 120 ms para no parpadear si los datos llegan enseguida | en bucle |

Reglas:

- **Sin esperas:** la acción ocurre al hacer clic y la animación va después. Lo que se cierra deja de recibir clics
  y teclado en ese instante.
- **Los montos no arrancan desde cero** al abrir una pantalla: se anima solo un cambio hecho mientras se mira.
- **Filtrar o paginar no anima** las filas que se van; solo se despide la que el usuario quitó.
- **`prefers-reduced-motion`:** no hay animaciones ni transiciones, y los contadores pasan directo al valor.
- **Foco con teclado:** borde azul de 2 px en todo, azul claro sobre la barra oscura. Los campos usan un halo de 3 px.
- **Solo CSS y lo que ya había.** No se usa la View Transitions API: mientras dura, el navegador no deja hacer
  clic en la página, y eso frena la revisión.

## Piezas (`components/ui`)

`tarjeta`, `tarjeta-viva`, `filas`, `campo` y `boton-texto` son utilidades CSS. En React: `Presencia` (abrir y
cerrar), `Esqueleto` y `FilaEsqueleto` (carga), `EstadoVacio` y `FilaVacia`, `Pastilla` (estado), `Contador`,
`Avatar` y `useAvisar()` (aviso de que algo quedó hecho). Los errores no van en un aviso que desaparece: se
quedan en la pantalla hasta que el usuario los cierre.

## Capturas

`antes/` y `despues/` tienen las mismas 15 pantallas en escritorio (1440 × 900) y laptop (1280 × 720), con datos
ficticios. [`movimiento.webm`](movimiento.webm) muestra las animaciones.
