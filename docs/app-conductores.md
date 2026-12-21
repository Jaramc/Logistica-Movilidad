# App de los conductores

La app web de los conductores está en **`https://<dominio>/conductor/`**. Reemplaza a la app de Power Apps: los
conductores no tienen cuenta de Microsoft 365, así que entran con **su cédula y una clave propia**. La sirve el
mismo servidor y el mismo backend que el panel, y el backend solo le devuelve a cada conductor **sus** datos.

Se instala en el celular como una app ("Agregar a pantalla de inicio") y funciona sin señal: los gastos y las
novedades se guardan en el celular y se envían solos cuando vuelve la señal.

## Qué puede hacer el conductor

- Ver su viaje abierto, su saldo y sus viajes anteriores.
- **Abrir un viaje**: placa, origen, destino, cliente, flete, anticipo y manifiesto (opcional). Necesita señal,
  porque el sistema revisa que la placa y el conductor no tengan otro viaje abierto.
- **Agregar un gasto**: tipo (Combustible, Peajes, Repuestos u Otros), foto del recibo (cámara o galería, hasta 4),
  valor, qué papel le dieron, quién le cobró (nombre, cédula o NIT y celular) y una nota. Ve la foto antes de
  enviarla y puede repetirla.
- Ver el estado de cada gasto (Recibido, En revisión, Aprobado o Rechazado con el motivo) y los mensajes de la oficina.
- **Avisar que terminó el viaje** (solo en los viajes que abrió desde la app): el viaje pasa a revisión.
- **Reportar una novedad** (por ejemplo, un giro que no le llegó).
- Bajar el PDF de la liquidación de sus viajes aprobados.

**No puede** editar ni borrar un gasto ya enviado. Es a propósito (antifraude): si se equivoca, manda una nota o
una novedad, y el revisor rechaza el soporte.

Lo que manda el conductor entra igual que lo que llegaba por SharePoint: el mismo lector (QR de la DIAN, Azure,
foto casi idéntica, duplicados) y las mismas alertas. En la revisión de soportes aparece como **"App del
conductor"**.

## Cómo se entrega el acceso (solo un Administrador)

1. En **Conductores**, busque al conductor y toque **"Crear acceso"**.
2. Aparece un **código temporal de 8 caracteres**. Se muestra una sola vez: cópielo o use el texto listo para
   WhatsApp.
3. Mándeselo al conductor por WhatsApp, junto con el enlace `https://<dominio>/conductor/`.
4. El conductor entra con su **cédula** y ese **código**. La app le pide crear su clave y aceptar la autorización
   de tratamiento de datos (Ley 1581). Desde ahí entra con su cédula y su clave.

El código sirve **una sola vez** y vence a las **72 horas**. Si vence o se pierde, use **"Restablecer acceso"**
para generar otro.

La columna **"Acceso a la app"** muestra el estado de cada conductor:

| Estado | Qué significa |
|---|---|
| Sin acceso | Nunca se le creó acceso, o se le quitó. |
| Pendiente de primer ingreso | Tiene un código temporal y todavía no lo ha usado. |
| Activo | Ya tiene su clave. Al lado aparece la fecha de su último ingreso. |
| Bloqueado | Se equivocó 5 veces seguidas con la clave. Se desbloquea solo a los 15 minutos, o con "Restablecer acceso". |

## Cómo instalar la app en el celular

**Android (Chrome):**

1. Abra `https://<dominio>/conductor/` en Chrome.
2. Toque el menú (los tres puntos) y luego **"Instalar app"** o **"Agregar a la pantalla principal"**.
3. Queda el ícono **"Viajes"** en la pantalla del celular.

**iPhone (Safari):**

1. Abra `https://<dominio>/conductor/` en **Safari** (en otro navegador no aparece la opción).
2. Toque el botón **Compartir** (el cuadro con la flecha hacia arriba).
3. Toque **"Agregar a pantalla de inicio"** y luego **"Agregar"**.

Con la app instalada, la sesión dura **30 días** desde el último uso. Después vuelve a pedir la cédula y la clave.

### Fotos del iPhone (HEIC)

La app **no recibe fotos en formato HEIC**. Convertirlas en el servidor necesitaría libheif, que tiene licencia
LGPL (no permitida en este proyecto), y la foto se guarda tal cual para conservar los datos que usan las alertas.
En la práctica casi no pasa: el iPhone entrega la foto en JPEG cuando se toma con el botón "Tomar foto" de la app.
Si un conductor ve el aviso de HEIC, que tome la foto con ese botón, o que cambie en el iPhone **Ajustes > Cámara >
Formatos > "Más compatible"**.

## Si el conductor olvida la clave

No hay "olvidé mi clave" por correo: los conductores no tienen correo registrado. El conductor llama a la oficina y
un Administrador toca **"Restablecer acceso"**. Sale un código nuevo y todas las sesiones abiertas del conductor se
cierran.

## Si el conductor pierde el celular (o se lo roban)

1. En **Conductores**, toque **"Quitar acceso"** y confirme. La sesión del celular perdido deja de servir en la
   siguiente petición.
2. Cuando el conductor tenga otro celular, toque **"Crear acceso"** y mándele el código nuevo.

Los gastos que estaban en el celular **sin enviar** (por falta de señal) se pierden con el celular: pídale al
conductor que mande esas fotos por WhatsApp y cárguelas desde el panel (**Cargar soportes**, ver
`docs/carga-desde-oficina.md`).

Desactivar a un conductor también le quita el acceso a la app.

## Sin señal

- Los gastos y las novedades se guardan en el celular (con la foto) y se envían solos cuando vuelve la señal, al
  abrir la app y cada minuto. La app muestra cuántos faltan ("2 gastos pendientes por enviar") y un botón
  **"Reintentar ahora"**.
- Cada envío lleva una clave única desde que se crea: aunque se reintente varias veces, la oficina lo recibe una
  sola vez.
- Si la oficina rechaza un envío (por ejemplo, el viaje ya estaba aprobado), la app lo muestra con el motivo y el
  conductor lo puede quitar de la lista.
- **Abrir un viaje sí necesita señal.**
- Si el conductor cierra sesión con envíos pendientes, la app le avisa: si confirma, se borran del celular.

## Límites

| Qué | Límite |
|---|---|
| Intentos de ingreso | 5 fallos seguidos bloquean la cuenta 15 minutos; además hay límite por IP y por cédula |
| Abrir viaje | 10 por hora |
| Gastos | 60 por hora |
| Novedades | 20 por hora |
| Foto | 15 MB cada una, hasta 4 por gasto; JPEG, PNG o WebP |

## Lo que falta antes de usarla con conductores reales

- **Autorización de datos (Ley 1581):** el texto está en `LogisticaBackend/Recursos/consentimiento-conductor.md`,
  marcado **PENDIENTE DE REVISIÓN POR LA EMPRESA**, con lo que la empresa debe completar entre corchetes (razón
  social, NIT, contacto, finalidades). Cuando la empresa lo apruebe, cambie también
  `ConsentimientoConductor.Version`: a todos los conductores se les vuelve a pedir que acepten.
- **Ícono:** la app usa un ícono genérico (un camión). Para poner el de la empresa, reemplace los
  `conductor-icono-*.png` de `LogisticaFrontend/public/` con las mismas medidas.
