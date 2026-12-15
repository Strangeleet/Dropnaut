<p align="center">
  <img src="src/Dropnaut.App/Assets/app-256.png" width="128" alt="El icono de Dropnaut: una gota con gorro de piloto">
</p>

<h1 align="center">Dropnaut</h1>

<p align="center">
  <a href="https://github.com/Strangeleet/Dropnaut/releases/latest"><img src="https://img.shields.io/github/v/release/Strangeleet/Dropnaut?label=descargar" alt="Última versión"></a>
</p>

<p align="center">
  <a href="https://ko-fi.com/strangeleet"><img src="docs/support-es.svg" width="520" alt="Apoya a Dropnaut en Ko-fi"></a>
</p>

<p align="center"><em><a href="README.md">Read in English</a></em></p>

Una app de escritorio para Windows que consigue drops de Twitch por ti. Elige la campaña de mayor
prioridad que puedes conseguir, busca un canal en directo que la ofrezca, lo ve en tu nombre,
muestra el progreso y reclama cada drop en cuanto se completa.

<p align="center">
  <img src="docs/screenshots/home.png" width="860" alt="La página Inicio: el drop que se está consiguiendo con su progreso, el canal que se está viendo, un resumen y la cola de campañas">
</p>

## Funciones

**Conseguir drops**

- **Sin que hagas nada.** Elige la campaña, busca un canal en directo con drops, lo ve por ti,
  muestra el progreso y reclama cada drop en cuanto se completa. Luego sigue con el siguiente.
- **Tus prioridades.** Una lista ordenada de juegos, una lista de juegos que nunca se ven y tres
  formas de seguir cuando la lista se acaba: solo mi lista, lo que termine antes o lo que vaya más
  justo de tiempo.
- **Sabe qué se puede conseguir.** Deja fuera las campañas cuya cuenta de juego no está vinculada
  (con un botón para vincularla) y aun así consigue insignias y emotes, que no necesitan cuenta
  vinculada.
- **El canal correcto, comprobado.** Ordena los canales en directo por espectadores, respeta las
  campañas limitadas a ciertos canales y confirma con Twitch que la campaña se puede conseguir ahí
  antes de gastar minutos.
- **Tu canal, si lo prefieres.** Elige tú el canal; se mantiene mientras siga en directo y siga
  contando.
- **Progreso sin adornos.** Los minutos tal como los informa Twitch, el tiempo que falta, a qué
  hora estará listo el drop, cuándo llegó el último informe y cuándo toca el siguiente.
- **Sigue sola.** Cuando una emisión termina, cambia de juego o pierde los drops, cuando los
  minutos dejan de contar o se cae la red, reintenta con esperas crecientes, cambia de canal o
  recarga su estado.
- **Pausa y reanuda** cuando quieras.

**Llevar la cuenta**

- **Campañas.** Todas las campañas activas y próximas con sus drops, filtros (en cola, vinculadas,
  sin vincular, próximas), búsqueda y un clic para priorizar, excluir, vincular la cuenta o abrir la
  campaña en Twitch.
- **Historial.** Cada drop otorgado a tu cuenta, por día, y las campañas que terminaste o que
  acabaron, con cómo quedó cada drop, incluso cuando Twitch ya no las muestra.
- **Actividad.** Un registro en lenguaje claro, con detalles técnicos si los pides, un botón para
  copiarlo y un acceso a la carpeta de registros.
- **Notificaciones** cuando se reclama un drop, con el estilo propio de la app o como
  notificaciones estándar de Windows, con un botón para probarlas.

**A gusto en Windows**

- **Bandeja del sistema.** Al cerrar o minimizar se va a la bandeja y sigue consiguiendo drops; el
  texto del icono muestra el progreso. La primera vez que cierras la ventana pregunta qué quieres
  hacer, y recuerda la respuesta si quieres.
- **Iniciar con Windows**, apagado de fábrica, directo a la bandeja.
- **Una sola instancia.** Abrir la app otra vez muestra la que ya está en marcha.
- **Rápida y ligera.** Un ejecutable nativo (NativeAOT): no hace falta instalar .NET, la ventana
  aparece en bastante menos de un segundo y la memoria se devuelve mientras está oculta.
- **Se actualiza sola** desde las versiones de este repositorio, verificando cada descarga, de
  forma automática o cuando tú digas; una versión que no quieras se puede omitir.
- **Inglés y español**, con cambio al instante; otro idioma es un archivo más.
- **Interfaz oscura** hecha con [Avalonia](https://avaloniaui.net/).

**Tu cuenta, a salvo**

- **Tres formas de iniciar sesión:** con tu navegador, importando un archivo de sesión o
  reutilizando una sesión que encuentre.
- La sesión se guarda **cifrada con DPAPI** para tu usuario de Windows, se envía **solo a Twitch**
  y **nunca se escribe en un registro**.
- El registro de Windows solo se toca por opciones que tú enciendes, y se limpia al apagarlas.
- **Pruébala sin cuenta.** `Dropnaut.exe --demo` muestra la app funcionando con campañas
  inventadas, sin enviar nada a ningún sitio.

## Capturas

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/campaigns.png" alt="La página Campañas: tarjetas con cada campaña, su estado y el progreso de cada drop">
      <br><b>Campañas</b>: todas las campañas y sus drops, con filtros, búsqueda y prioridad en un clic.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/priority.png" alt="La página Prioridad: la lista ordenada de juegos, qué ver cuando la lista se acaba y los juegos excluidos">
      <br><b>Prioridad</b>: tu lista, qué hacer cuando se acaba y los juegos que se dejan fuera.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/history.png" alt="La página Historial: los drops reclamados, agrupados por día">
      <br><b>Historial</b>: cada drop otorgado a tu cuenta, por día.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/finished.png" alt="La página Historial: campañas terminadas con cómo quedó cada drop">
      <br><b>Campañas terminadas</b>: cómo quedó cada drop cuando la campaña acaba.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/settings.png" alt="La página Ajustes: opciones de drops, comportamiento de la ventana y la bandeja, y notificaciones">
      <br><b>Ajustes</b>: drops, ventana y bandeja, notificaciones, idioma, actualizaciones, cuenta y datos.
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/notification.png" alt="La notificación que muestra la app cuando se reclama un drop">
      <br><b>Notificación</b>: lo que ves cuando se reclama un drop.
    </td>
  </tr>
</table>

<sub>Las capturas se tomaron en la demo, con la interfaz en inglés: las campañas, las recompensas y
las imágenes son reales, de Twitch; la cuenta, su progreso y los canales son inventados.</sub>

## Qué hace

1. **Comprueba tu sesión de Twitch** y carga el inventario y las campañas actuales y próximas.
2. **Decide qué ver** según tu lista de prioridad, tus exclusiones y si la cuenta del juego está
   vinculada.
3. **Elige el mejor canal en directo** con drops activados (dentro de los canales que permite cada
   campaña) y confirma con Twitch que la campaña se puede conseguir ahí. También puedes elegir el
   canal tú.
4. **Muestra el progreso** tal como lo informa Twitch: escucha los avisos en directo y, cuando no
   llegan, se lo pregunta a Twitch.
5. **Reclama** los drops completados y pasa al siguiente.
6. **Se recupera sola**: cuando el directo termina, cambia de juego o pierde los drops, cuando los
   minutos dejan de contar o se cae la red, reintenta, cambia de canal o recarga su estado.

### Cada cuánto se actualiza el progreso

Twitch cuenta el tiempo visto en minutos enteros y lo informa más o menos una vez por minuto, así
que ese es el ritmo real de los números. Debajo de la barra de progreso la app indica cuándo llegó
el último dato, de dónde vino (un aviso en directo o una consulta) y cuándo toca el siguiente.
Entre uno y otro la barra avanza como estimación.

### Cuando un canal deja de emitir

La app lo detecta (el directo termina, el canal cambia de juego, se desactivan los drops o los
minutos dejan de contar) y pasa a otro por su cuenta. No elige al azar: ordena los canales en
directo y gana el que tiene más espectadores entre los que Twitch confirma para la campaña. Un
canal elegido a mano se mantiene mientras siga en directo y contando.

## Instalación

Descarga `Dropnaut-<versión>-win-x64.zip` desde la
[última versión](https://github.com/Strangeleet/Dropnaut/releases/latest), descomprímelo donde
quieras y ejecuta `Dropnaut.exe`. Necesita Windows 10 u 11 de 64 bits y nada más.

La primera vez, Windows puede mostrar un aviso azul que dice «Windows protegió su PC». En
[Preguntas frecuentes](#preguntas-frecuentes) se explica por qué y qué hacer.

## Uso

| Página         | Para qué sirve                                                                                   |
| -------------- | ------------------------------------------------------------------------------------------------ |
| **Inicio**     | El drop en curso (imagen, progreso, tiempo restante, canal y juego), la cola y un resumen. Aquí se puede cambiar de canal. |
| **Campañas**   | Todas las campañas con sus drops. Filtros, búsqueda y botones para priorizar, excluir o vincular la cuenta. |
| **Prioridad**  | El orden de tu lista, los juegos excluidos y qué hacer cuando no queda nada de la lista. Los juegos se añaden desde un desplegable con los juegos que tienen campañas. |
| **Historial**  | Todos los drops que has reclamado, por día, y las campañas que completaste o que finalizaron, con el estado en que quedó cada drop. |
| **Actividad**  | Un registro legible de lo que va pasando. Se puede copiar y abrir la carpeta de registros.        |
| **Ajustes**    | Opciones de drops, ventana y bandeja, notificaciones, idioma, actualizaciones, cuenta y datos.    |

**Al cerrar la ventana.** El botón de cerrar significa «ocultar» para unos y «salir» para otros,
así que la primera vez que cierras la ventana la app pregunta: seguir en la bandeja o salir. Marca
*Recordar mi elección* y deja de preguntar; en *Ajustes* está la misma elección (preguntar siempre,
seguir en la bandeja, salir de la aplicación), así que siempre se puede cambiar. Minimizar también
oculta la ventana en la bandeja, salvo que lo apagues. Desde la bandeja, *Salir* en el menú del
icono cierra la app.

**Al abrir la app** siempre se muestra su ventana. Solo se ejecuta una instancia a la vez: al
abrirla de nuevo se muestra la que ya está en marcha, también si estaba oculta en la bandeja.

**Las notificaciones** al reclamar un drop tienen dos estilos, que se eligen en *Ajustes*: la
tarjeta propia de la app en la esquina de la pantalla, o una notificación estándar de Windows que
además queda en el centro de notificaciones. *Enviar una prueba* muestra cómo se ve la elegida.

**Iniciar con Windows** viene apagado. La app solo escribe en el registro de Windows como resultado
de opciones que tú activas: la clave `Run` de tu usuario para *Iniciar con Windows* y el nombre de
la app para las notificaciones de estilo Windows. Ambas se quitan al apagar la opción. Si mueves la
carpeta de la app con *Iniciar con Windows* activado, la entrada se apunta al nuevo lugar la
próxima vez que la app arranca. Cuando es Windows quien inicia la app, va directo a la bandeja sin
mostrar la ventana; *Iniciar oculta en la bandeja* lo apaga.

### Historial

*Historial* responde a «¿ese sí lo conseguí?» cuando la campaña ya no aparece. Tiene dos listas:

- **Drops reclamados**: todas las recompensas que Twitch ha entregado a tu cuenta, de la más
  reciente a la más antigua, con la hora de entrega. Es el registro del propio Twitch, así que
  incluye también lo reclamado en la web o antes de usar la app. El juego y la campaña se muestran
  en las recompensas que la app ha visto.
- **Campañas terminadas**: las campañas que completaste y las que finalizaron después de que
  avanzaras en ellas, con cada drop marcado como reclamado (y cuándo), sin completar (con los
  minutos que llevabas) o no conseguido. Si un drop se vio completo pero no se reclamó, la tarjeta
  indica hasta cuándo deja Twitch reclamarlo y te abre el inventario de Twitch.

Twitch deja de listar una campaña más o menos un día después de que finaliza y nunca informa los
minutos de una que ya acabó, así que la app lleva su propio registro: las campañas en las que
avanzaste se recuerdan 45 días después de finalizar. De una campaña que finalizó con la app
cerrada puede decir igualmente si cada drop se reclamó, pero no cuántos minutos llevabas.

### Idioma

El inglés es el idioma base y el español viene incluido; se elige en *Ajustes → Idioma*. El cambio
se aplica al momento. El registro de actividad y los archivos de registro se escriben siempre en
inglés.

Para añadir un idioma, copia [`src/Dropnaut.App/Assets/Lang/en.json`](src/Dropnaut.App/Assets/Lang/en.json)
como `<código>.json` (por ejemplo `pt.json`), traduce los textos y pon en `Language.Name` el nombre
del idioma en ese mismo idioma. Para probar una traducción sin recompilar, deja el archivo en
`%LOCALAPPDATA%\Dropnaut\lang\`. Lo que le falte a una traducción se muestra en inglés, y las
pruebas comprueban que todos los idiomas tienen los mismos textos y marcadores.

### Actualizaciones

Poco después de arrancar, y luego dos veces al día, la app pregunta a GitHub si hay una versión más
nueva en este repositorio. Cuando la hay, aparece un aviso en la parte inferior de la ventana, y
una notificación si la app está en la bandeja. Tiene tres respuestas:

- **Actualizar y reiniciar** descarga la versión, la verifica y reinicia la app.
- **Más tarde** oculta el aviso hasta que vuelvas a abrir la app; queda un botón en la parte
  superior de la ventana.
- **Omitir esta versión** acaba con los avisos de esa versión, en este arranque y en los
  siguientes. De la versión posterior se avisa como siempre, y la omitida se puede instalar desde
  *Ajustes → Actualizaciones*.

Con la instalación automática activada en *Ajustes → Actualizaciones*, la app se actualiza sin
preguntar y lo dice la próxima vez que mires su ventana. La comprobación en sí también se puede
desactivar ahí.

Una copia instalada con winget se actualiza con winget, porque winget lleva la cuenta de los
archivos que instaló: la app nunca los reemplaza ella misma ni ofrece instalar actualizaciones
automáticamente. Avisa de una versión cuando winget ya la tiene, y el aviso da el comando que hay
que ejecutar después de salir de la app desde su icono de la bandeja,
`winget upgrade Strangeleet.Dropnaut`, con un botón que lo copia.

La actualización se comprueba antes de instalarse: tiene que venir de las versiones de este
repositorio, coincidir con el tamaño y el SHA-256 que GitHub publica para el archivo, y contener el
ejecutable de la app. Una versión cuyo paquete no tiene SHA-256 publicado no se instala; el botón
abre su página. Los archivos en uso se apartan y los nuevos ocupan su lugar; si algo falla,
se restauran los anteriores. No se envía nada sobre ti ni sobre tu cuenta de Twitch: la petición
solo lleva el nombre y la versión de la app.

### Opciones de línea de comandos

| Opción                     | Efecto                                                                      |
| -------------------------- | --------------------------------------------------------------------------- |
| `--minimized`              | Arranca oculta en la bandeja. Es lo que usa la entrada de *Iniciar con Windows*. |
| `--data-dir <carpeta>`     | Usa otra carpeta de datos (permite instalaciones separadas).                |
| `--import-from <carpeta>`  | Carpeta donde buscar el `cookies.jar` y el `settings.json` que importar.    |
| `--demo`                   | Muestra la app funcionando con campañas inventadas y una cuenta inventada. Sin iniciar sesión, sin enviar nada a Twitch y sin guardar nada: usa una carpeta temporal propia, que se vacía en cada arranque. |
| `--demo <archivo>`         | Lo mismo, con las campañas de un archivo JSON como [`docs/screenshots/demo.json`](docs/screenshots/demo.json), el que está detrás de las capturas de esta página. Solo se descargan las imágenes a las que apunta. |

## Sesión de Twitch

Dropnaut necesita una sesión de Twitch. Hay cuatro formas de dársela:

- **Iniciar sesión con mi navegador.** Abre el inicio de sesión de Twitch en una pestaña de tu
  navegador de siempre, donde ya tienes tus cuentas abiertas, así que no hay nada que volver a
  escribir. Twitch entrega la sesión a su propio sitio, no a la app: el inicio de sesión termina
  en la página principal de Twitch con la sesión en la dirección
  (`https://www.twitch.tv/#access_token=…`). Copia esa dirección (`Ctrl+L` y luego `Ctrl+C`) y
  eso es todo: un aviso pequeño sobre el navegador te lo recuerda, y Dropnaut nota la copia, toma
  la dirección del portapapeles, lo vacía e inicia sesión. Mientras espera solo mira lo que se
  copia en busca de esa dirección; nunca toma nada más.

  Esa dirección es una llave de tu cuenta. Se queda en esa pestaña y en el historial de tu
  navegador hasta que cierres la una y borres lo otro, y en el historial del portapapeles de
  Windows (`Win+V`) si lo tienes activado. Cerrar sesión desde *Ajustes* deja sin valor todas
  esas copias, porque entonces es el propio Twitch quien termina la sesión. Usa la forma
  siguiente si prefieres no dejar nada.
- **Usar una ventana de navegador aparte.** Abre una ventana de Edge, Chrome u otro navegador
  basado en Chromium con un perfil temporal propio, sin ninguna sesión iniciada, y por eso Google
  o Twitch te vuelven a pedir tu cuenta ahí. La app lee sola la dirección en la que termina el
  inicio de sesión, la ventana se cierra y el perfil temporal se borra: en tu navegador no queda
  nada.

  Un navegador solo deja que un programa lea sus direcciones en un perfil arrancado para eso,
  nunca en el tuyo de todos los días, y eso es lo que mantiene a otros programas fuera de tus
  sesiones. Por eso la primera forma necesita que copies la dirección y esta necesita una ventana
  propia. Los códigos de inicio de sesión de Twitch (su página de «activar dispositivo») tampoco
  lo evitan: Twitch solo los da a identidades a las que no muestra las campañas de drops.
- **Importar desde un archivo.** En la pantalla de inicio de sesión o en *Ajustes → Cuenta de
  Twitch*, con *Importar sesión…*: un archivo `cookies.jar` (una lista JSON de cookies con
  `auth-token` y `unique_id` para `twitch.tv`).
- **Reutilizar una sesión que encuentre (automático).** Si no tiene sesión propia, al arrancar
  busca un `cookies.jar` en su carpeta y en las carpetas superiores. Si Twitch acepta el token, se
  usa sin preguntar. Si junto a él hay un `settings.json`, se importan una sola vez la lista de
  prioridad, las exclusiones y el modo de prioridad. Nunca cambia por su cuenta las opciones de
  arranque.

El token es un secreto y se trata como tal:

- Se guarda **cifrado con DPAPI** (ámbito de usuario de Windows) en `session.bin`. Solo tu usuario,
  en este equipo, puede descifrarlo.
- Solo se envía a `gql.twitch.tv` e `id.twitch.tv`, siempre por HTTPS, y al websocket de Twitch.
  Las imágenes y la búsqueda de actualizaciones usan conexiones aparte que nunca lo llevan.
- Nunca se escribe en los registros, tampoco en `crash.log`: todo texto que va a uno pasa antes
  por un filtro que oculta el token y cualquier otra cosa con su forma.

Si cierras sesión desde *Ajustes*, la sesión se borra de este equipo y se le pide a Twitch que la
termine, así que el token deja de servir esté donde esté una copia suya. La única excepción es una
sesión importada del archivo de otra app: esa se deja abierta en Twitch, porque la otra app la
sigue usando. Después de cerrar sesión, la app también deja de importar sesiones automáticamente
hasta que vuelvas a iniciar sesión o a importar una.

## Dónde se guardan los datos

Todo está en `%LOCALAPPDATA%\Dropnaut\` (o en la carpeta indicada con `--data-dir`):

| Elemento         | Contenido                                                          |
| ---------------- | ------------------------------------------------------------------ |
| `settings.json`  | Preferencias: prioridad, exclusiones y opciones.                   |
| `session.bin`    | La sesión de Twitch, cifrada con DPAPI.                            |
| `cache\`         | Carátulas e iconos descargados (se limpian a los 30 días) y la lista de juegos conocidos. |
| `history.json`   | Recompensas reclamadas y campañas terminadas, para la página *Historial*. |
| `logs\`          | Un registro por día y, si alguna vez lo hay, `crash.log`.          |
| `lang\`          | Traducciones adicionales opcionales.                               |
| `update\`        | Carpeta de trabajo del actualizador.                               |

Borrar esa carpeta deja la app como recién instalada.

## Compilar

| Para…                 | Necesitas                                                                    |
| --------------------- | ---------------------------------------------------------------------------- |
| Compilar y probar     | El [SDK de .NET 11](https://dotnet.microsoft.com/download).                   |
| Publicar (NativeAOT)  | Además, Visual Studio o Build Tools con *Desarrollo para el escritorio con C++*. |

```powershell
dotnet build
```

```powershell
dotnet test --project tests/Dropnaut.Tests
```

```powershell
dotnet run --project src/Dropnaut.App
```

Las advertencias se tratan como errores, así que la compilación tiene que acabar con 0 errores y
0 advertencias.

### Publicar una versión

1. Pon la nueva versión en `AppVersion`, en [`Directory.Build.props`](Directory.Build.props).
2. Publica y empaqueta:

   ```powershell
   .\publish.ps1
   ```

   Deja la app en `dist\` (`Dropnaut.exe`, las tres bibliotecas nativas del motor gráfico que van
   a su lado, `LICENSE.txt` y `THIRD-PARTY-NOTICES.txt`) y el paquete en
   `artifacts\release\Dropnaut-<versión>-win-x64.zip`. Los avisos los escribe
   `tools\make-notices.ps1` a partir de los paquetes que usó la compilación; se detiene si un
   paquete no tiene entrada en él, así que una dependencia nueva no puede publicarse sin su licencia.
3. Analiza en VirusTotal el paquete y el ejecutable que lleva dentro:

   ```powershell
   .\tools\virustotal.ps1 -UpdateReadme
   ```

   Busca los dos archivos por su SHA-256, sube los que VirusTotal no conoce, espera a los motores y
   dice cuáles marcaron un archivo, si alguno lo hizo. Si ninguno lo marcó, escribe el resultado en
   [Preguntas frecuentes](#se-ha-analizado-en-busca-de-malware), para confirmarlo en un commit
   cuando la versión ya esté publicada. Si un motor marca un archivo, detente ahí: reporta el falso
   positivo a su fabricante (Microsoft los recibe en su
   [página de envío](https://www.microsoft.com/en-us/wdsi/filesubmission)) y explícalo en las
   preguntas frecuentes.

   Necesita una clave de la API de VirusTotal; basta la gratuita de una
   [cuenta de VirusTotal Community](https://www.virustotal.com/gui/join-us). Guárdala una vez con
   `.\tools\virustotal.ps1 -SetKey`: la comprueba y la guarda cifrada para tu usuario de Windows
   (DPAPI) en `%USERPROFILE%\.dropnaut\virustotal.key`; si `VT_API_KEY` está definida, usa esa.
   La API gratuita admite cuatro peticiones por minuto, así que un análisis tarda unos minutos.
4. Crea la versión en GitHub con ese zip adjunto y la etiqueta `v<versión>`:

   ```powershell
   gh release create v0.4.13 artifacts\release\Dropnaut-0.4.13-win-x64.zip --title "v0.4.13" --generate-notes
   ```
5. Propónla a WinGet:

   ```powershell
   .\tools\winget.ps1 -Submit
   ```

   Escribe los manifiestos de la versión publicada (su dirección, su SHA-256 y su fecha salen de
   GitHub) en `artifacts\winget\<versión>`, los comprueba con `winget validate` y abre el pull
   request a [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) desde tu fork, que
   crea o pone al día antes. Sin `-Submit` solo los escribe y los comprueba. Después, la validación
   de WinGet instala el paquete en una máquina limpia; cuando un responsable acepta el pull request,
   `winget upgrade` ofrece la versión nueva.

Las copias instaladas la encuentran en su siguiente comprobación. El actualizador toma la última
versión que no sea borrador ni preliminar y, dentro de ella, el archivo cuyo nombre termina en
`-win-x64.zip`. Las versiones tienen que poder leerse sin iniciar sesión, así que el repositorio
debe ser público para que las actualizaciones funcionen.

`publish.ps1` ejecuta `dotnet publish src/Dropnaut.App -c Release -o dist` después de añadir la
carpeta del instalador de Visual Studio al `PATH`, porque en algunos equipos el enlazador falla con
`'vswhere.exe' is not recognized` si no se hace.

### Por qué NativeAOT

Se midieron las dos opciones con el mismo código en el mismo equipo:

| Medida                              | NativeAOT (elegida)         | ReadyToRun + recorte (un solo archivo) |
| ----------------------------------- | --------------------------- | -------------------------------------- |
| Ventana visible, arranque en caliente | ~0,2 s                    | ~0,55 s                                |
| Ventana visible, primer arranque    | ~2,5 s                      | ~4,4 s                                 |
| Memoria con la ventana abierta      | ~158 MB (118 MB privados)   | ~196 MB (128 MB privados)              |
| Hilos                               | 37                          | 45                                     |
| Tamaño publicado                    | 44 MB (exe + 3 DLL)         | 70 MB (un exe)                         |

NativeAOT arranca más del doble de rápido, usa menos memoria y ocupa menos. Su único inconveniente
es que publica el exe junto a tres bibliotecas nativas en vez de un único archivo. Oculta en la
bandeja, la app suelta las imágenes que tiene cargadas y devuelve a Windows la memoria que no usa.

## Organización del código

```
Dropnaut.slnx
Directory.Build.props         Nombre de la app, versión, repositorio y ajustes comunes de compilación
src/
  Dropnaut.Core/              Lógica sin interfaz
    Auth/                     Sesión cifrada, importación e inicio de sesión con navegador
    Config/                   Ajustes y rutas
    Infra/                    Registro de actividad, esperas crecientes, límite de peticiones
    Model/                    Campañas, drops, juegos y canales
    Twitch/                   Cliente GQL, websocket, reproducción y lectura de respuestas
    Engine/                   Reglas, planificador, selector de canal, vigilante y el motor
    History/                  Registro de recompensas reclamadas y campañas terminadas
    Update/                   Búsqueda de versiones, descarga, verificación y cambio de archivos
  Dropnaut.App/               Interfaz Avalonia (MVVM con CommunityToolkit.Mvvm)
    Services/                 Anfitrión de la app, caché de imágenes, instancia única, notificaciones
    Localization/             Carga de idiomas y la extensión de textos para XAML
    Assets/Lang/              Un archivo JSON de textos por idioma
    ViewModels/  Views/       Un par por página
    Controls/  Styles/        Controles propios, paleta, iconos y estilos
tools/
  make-icon.py                Dibuja el icono de la app en todos los tamaños
  make-support-button.py      Dibuja el botón de apoyo animado de esta página
  make-notices.ps1            Escribe los avisos de terceros que van en el paquete
  virustotal.ps1              Analiza una versión en VirusTotal y pone el resultado en el FAQ
  winget.ps1                  Escribe los manifiestos de WinGet de una versión y los propone
docs/                         Imágenes que usa esta página
  screenshots/                Las capturas y el archivo de demo con el que se tomaron
tests/
  Dropnaut.Tests/             Pruebas de lectura, reglas, selección, motor, historial, actualizador e idiomas
```

El motor es un único bucle que recibe señales (avisos en directo, resultados de la reproducción,
órdenes de la interfaz) y, después de cada una, vuelve a comprobar qué debería estar viendo. Todo
el trabajo de red ocurre fuera del hilo de la interfaz.

### Cambiar el nombre de la app

El nombre, el repositorio desde el que se actualiza y el enlace de apoyo se definen en un solo
lugar: `AppName`, `AppRepository` y `AppSupportUrl` en `Directory.Build.props`. De ahí salen el
nombre del ejecutable, el título de la ventana, la carpeta de datos, el nombre de la instancia
única y la entrada de inicio. Dejar vacío `AppRepository` o `AppSupportUrl` quita el actualizador o
el botón de apoyo.

Una instalación guarda cosas bajo el nombre de la app, así que al cambiar `AppName` hay que añadir
el anterior a `AppFormerNames` (si son varios, separados por `;`). El primer arranque con el nombre
nuevo mueve la carpeta de datos, lee la sesión guardada con el nombre anterior y la guarda con el
nuevo y, con *Iniciar con Windows* activado, sustituye la entrada de inicio. Nadie tiene que volver
a iniciar sesión.

El icono lo dibuja un script, así que se puede cambiar y volver a generar en todos los tamaños
(necesita Python con Pillow): `python tools/make-icon.py src/Dropnaut.App/Assets`. El botón de apoyo
del principio de esta página se dibuja a partir del mismo personaje:
`python tools/make-support-button.py docs`.

Las capturas se toman en la demo, para que nunca muestren la cuenta de nadie:
`Dropnaut.exe --demo docs\screenshots\demo.json` muestra campañas reales junto a una cuenta
inventada.

## Preguntas frecuentes

### Windows dice «Windows protegió su PC» al abrirla

Ese aviso azul es SmartScreen de Microsoft Defender. Significa que Windows todavía no conoce el
programa, no que le haya encontrado algo malo: Dropnaut no está firmada con un certificado de editor
de pago, y SmartScreen muestra esto con cualquier programa así hasta que suficiente gente lo ha
ejecutado. Pulsa **Más información** y luego **Ejecutar de todas formas**. Solo lo pregunta la
primera vez.

Si prefieres comprobarla antes de ejecutarla:

- Descárgala solo desde las [versiones](https://github.com/Strangeleet/Dropnaut/releases) de este
  repositorio.
- Compara el archivo con el SHA-256 que GitHub muestra junto a él en la página de la versión:

  ```powershell
  Get-FileHash .\Dropnaut-<versión>-win-x64.zip -Algorithm SHA256
  ```
- Todo el código está aquí, y [Compilar](#compilar) explica cómo hacer tú el mismo paquete.

### ¿Se ha analizado en busca de malware?

Sí. El paquete de la versión 0.4.12 y el ejecutable que lleva dentro se analizaron en VirusTotal el
2026-12-14, y ningún motor marcó ninguno de los dos:

| Archivo                       | Resultado       | Informe |
|-------------------------------|-----------------|---------|
| `Dropnaut-0.4.12-win-x64.zip` | 0 de 66 motores | [VirusTotal](https://www.virustotal.com/gui/file/2fc1e81fba8a9539e1182e25131c7334767377644b2691aa881d0b1d8091fe3c) |
| `Dropnaut.exe`                | 0 de 69 motores | [VirusTotal](https://www.virustotal.com/gui/file/b21704b1b0f1bb0902e825cb4e718c74029942a352526f433b22ffac3c115e37) |

Cada informe corresponde a un archivo exacto: su dirección termina en el SHA-256 de ese archivo, que
puedes comparar con lo que descargaste. Para comprobar tú cualquier otra versión, arrastra su zip a
[virustotal.com](https://www.virustotal.com/gui/home/upload).

### Mi antivirus la marca

Les puede pasar a los programas pequeños, nuevos y sin firma: algunos antivirus desconfían de ellos
solo por eso, y dan un nombre genérico terminado en `!ml` o un aviso de «aplicación potencialmente no
deseada». Comprueba la descarga como se explica arriba y, si coincide, por favor
[abre un issue](https://github.com/Strangeleet/Dropnaut/issues) diciendo qué antivirus fue y qué
nombre dio, para reportar el falso positivo a su fabricante.

## Solución de problemas

- **El progreso no avanza y hay otra app o pestaña viendo Twitch con la misma cuenta.** Twitch
  acredita un solo directo a la vez por cuenta, así que los minutos se reparten. Deja solo una.
- **«Sin conexión».** La app reintenta sola con esperas crecientes; *Reintentar ahora* lo hace al
  momento.
- **De pronto pide iniciar sesión.** Twitch invalidó el token. Inicia sesión con el navegador o
  importa una sesión nueva.
- **Una campaña no se está consiguiendo.** Mira su tarjeta en *Campañas*: puede que su cuenta no
  esté vinculada, que esté excluida, o que esté fuera de tu lista con el modo *Solo mi lista*.
- **«Tienes la última versión» pero existe una más nueva.** El actualizador solo ve las versiones
  públicas.

## Apoyo

Dropnaut es gratis. Si te ahorra tiempo, puedes invitarme un café en Ko-fi: las donaciones son lo
que mantiene vivo este proyecto.

<p align="center">
  <a href="https://ko-fi.com/strangeleet"><img src="docs/support-es.svg" width="520" alt="Apoya a Dropnaut en Ko-fi"></a>
</p>

## Licencia y aviso legal

Dropnaut es software libre bajo la [licencia MIT](LICENSE). El paquete de cada versión incluye además
`THIRD-PARTY-NOTICES.txt`, con las licencias de aquello con lo que está hecha: .NET, Avalonia, Skia,
HarfBuzz, ANGLE, la tipografía Inter y otras.

Dropnaut es un proyecto independiente. No está afiliado a Twitch Interactive, Inc., ni cuenta con su
respaldo o patrocinio; «Twitch» es una marca de su propietario. La app ve directos por ti con tu
propia cuenta, algo que los términos de Twitch pueden no permitir: decidir si usarla, y lo que eso
pueda suponer para tu cuenta, te corresponde a ti. Se ofrece sin garantía de ningún tipo, como dice
la licencia.
