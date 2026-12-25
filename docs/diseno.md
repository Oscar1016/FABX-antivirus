# Diseño: antivirus de señuelos en tres capas (Windows 11)

Fecha: 2026-12-06 · Estado: aprobado · Nombre del proyecto: **FABX** (Fake Antivirus Blocker by Xia); repositorio `FABX-antivirus`.

## 1. Para qué y por qué

El usuario perdió todas sus contraseñas por un "launcher de hacks" de Roblox: un programa que parecía normal y que era un *infostealer* (ladrón de información). Quiere un programa que **impida que un ladrón así se lleve sus datos de verdad**, no solo que avise después.

Lo usarán él, sus amigos y quien lo quiera desde GitHub. Solo Windows 11. Sin firma de código. Más adelante, cuando el proyecto tenga usuarios y recorrido, se pedirá la firma gratuita de SignPath Foundation (la revisan a mano y piden un proyecto con reputación). Para no cerrarse esa puerta, desde ya: licencia OSI, compilación automática en runners de GitHub desde el repositorio público, sin piezas cerradas.

Idea de partida: el proyecto *A Better Antivirus* (ABA), que pone contraseñas y carteras falsas y congela al programa que las abre. Problema de ese enfoque solo: si el ladrón lee primero los archivos reales, ya tiene los datos en memoria. Por eso este diseño añade dos capas más, y la tercera (sin internet) es la que garantiza que los datos no salen.

## 2. Objetivos, no-objetivos y anti-objetivos

**Objetivos**
- Que un ladrón de información típico (el de un launcher de hacks, un crack, un "mod") **no consiga enviar** contraseñas, cookies, la sesión de Roblox, el token de Discord ni carteras de cripto.
- Congelar al ladrón (no matarlo de golpe) y preguntar al usuario qué hacer, con información clara.
- Que Windows Defender y la gran mayoría de antivirus de VirusTotal **no lo marquen como virus**.
- Ligero: sin escaneos en segundo plano, CPU en reposo ~0 %, objetivo < 100 MB de memoria entre servicio y bandeja.
- Fácil de instalar y de desinstalar del todo (dejar Windows como estaba).

**No-objetivos**
- No sustituye a Windows Defender (debe seguir activo; el programa lo dice).
- No detecta virus por firmas ni escanea archivos.
- No protege contra malware que ya tiene permisos de administrador y quiere apagar la protección (se intenta frenar *antes*, §5.4, sin garantía).
- No protege contra ransomware ni mineros (quizá en el futuro).
- Sin alertas al móvil, sin cuentas, sin nube.
- Sin actualizaciones a espaldas del usuario (justo el problema de confianza de ABA). Desde la 0.6.0 FABX avisa de una versión nueva y la instala si el usuario pulsa "Actualizar" y acepta el aviso de Windows (§5.8); nunca sola.

**Anti-objetivos (sería un fracaso aunque "funcione")**
- Que rompa o borre datos reales del usuario (perfiles de navegador, Discord, Roblox, carteras).
- Que congele Windows o programas legítimos a menudo (falsas alarmas constantes → el usuario lo desinstala).
- Que los antivirus lo marquen como malware.
- Que el propio programa abra un agujero (por ejemplo, que un malware sin permisos pueda usarlo para aprobarse a sí mismo).
- Que envíe datos del usuario a cualquier sitio. La única conexión a internet es la de las versiones nuevas (0.6.0, §5.8): va a GitHub, no lleva ningún dato y se puede apagar.

## 3. Restricciones

- Windows 11 **22H2 o posterior** (trae .NET Framework 4.8.1; 21H2 ya no tiene soporte de Microsoft). x64 primero; Arm64 después si no complica. Ediciones Home y Pro.
- Sin driver de núcleo (exigiría firma EV y aprobación de Microsoft). Consecuencia aceptada: no se puede interceptar nada *antes* de que ocurra con garantía; todo es "reaccionar en milisegundos", y por eso la capa 3 es la red de seguridad.
- Sin firma de código: SmartScreen avisará de "editor desconocido". Se compensa con código limpio (§7). Qué hace falta para pedirla gratis, y la solicitud ya preparada: [firma-de-codigo.md](firma-de-codigo.md).
- Con Smart App Control encendido Windows lo bloqueará: el instalador lo dice claramente y **no** pide apagarlo.
- Ningún dato del usuario sale del PC.

## 4. Enfoques considerados

1. **Solo cebos (como ABA).** Sencillo. Hueco: si el ladrón lee primero lo real, cuando toca un cebo ya tiene los datos en memoria.
2. **Tres capas: cebos + guardia de archivos reales + cuarentena de internet.** *Elegido por el usuario.* Más trabajo y alguna aprobación inicial de programas sin firmar, pero la capa de internet es la que de verdad impide el envío.
3. **Caja aislada (Windows Sandbox) para abrir lo dudoso.** Lo más seguro, pero los hacks que deben tocar el Roblox real no funcionan y depende de que el usuario se acuerde. **Aplazado** como extra futuro.

Descartados para el *cómo*: driver de núcleo (inviable sin firma EV + Microsoft) y vigilar cambios de archivos con FileSystemWatcher (no ve lecturas).

## 5. Cómo funciona

### 5.1 Piezas

- **Servicio de Windows** (`LocalSystem`, inicio automático, reinicio automático si se cae, permisos por defecto: solo administradores pueden pararlo). Hace todo lo que necesita privilegios: cebos, sesiones ETW de procesos y archivos, oplocks, congelar procesos, reglas de firewall. Sin ventana. Guarda su estado (procesos congelados pendientes, aprobaciones, inventario de cambios) en una carpeta de `ProgramData` solo para administradores.
- **El motor, por dentro** (`FABX.Core/Engine`, dividido en la 0.7.0; antes era una sola clase de 2.459 líneas). `FabxEngine` es solo la fachada: arranca, para y une las piezas. Cada pieza tiene un trabajo:
  - `Watchers` vigila (ETW), `EventIntake` recibe y para al momento lo que tiene que esperar, y `EventDecider` decide, con `ProcessInspector` (quién es), `HoldRules` (quién se para mientras se le identifica) y `DecisionEngine` (las reglas);
  - `DecoyKeeper` cuida los cebos y `RealFileKeeper` los archivos reales;
  - `ProcessGroupFreezer` congela, `FrozenWatchdog` vigila que nadie despierte a un congelado, `ThiefNetwork` lleva sus reglas de internet y `GroupDecisions` hace lo que dice el usuario;
  - `StatusReport` es lo que ve la bandeja, y `UpgradeFrom02` deshace lo que quede de la 0.2.0.

  Comparten un `EngineCore`: el estado, su único cerrojo y los avisos. **Con el cerrojo puesto nadie espera a nada:** no se calcula ningún hash, no se habla con el firewall y, desde la 0.7.0, no se escribe en el disco. Lo que se guarda se copia a memoria y lo escribe `StateWriter` fuera, siempre lo último y nunca dos veces lo mismo; quien necesita saber que ya está en el disco (al crear un cebo, al decidir sobre un congelado) lo espera sin el cerrojo. Lo que se sabe de cada proceso es una sola ficha (`KnownProcesses`): al llenarse se olvida la más antigua, nunca la de un congelado.
- **App de bandeja** (una por usuario con sesión, sin privilegios, arranca al iniciar sesión mediante el mecanismo estándar del instalador; nunca claves `Run` escritas por el servicio). Muestra avisos, ventanas de decisión, historial y la ventana principal (§5.6).
- **Comunicación** servicio ↔ bandeja por *named pipe* local con ACL restringida. El servicio comprueba que el cliente es nuestra app instalada: su ejecutable está en la carpeta de confianza (la del propio servicio, en la que solo escriben SYSTEM, Administradores y TrustedInstaller, y cuyo contenido y carpeta superior también son suyos) y el cliente tiene el nivel que esa ruta y su token permiten. No compara hashes.
- **Las aprobaciones se confirman con el aviso de Windows (UAC).** Un malware que corre como el usuario podría inyectarse en la bandeja o simular clics en "Es mío". Por eso las decisiones que *dejan pasar* algo ("Es mío", "Confío") las confirma un pequeño ayudante que se eleva con UAC: ese aviso sale en el escritorio seguro, donde ningún programa puede pulsar por el usuario. Las decisiones que *bloquean* ("Cerrar") no piden nada. Las aprobaciones son poco frecuentes.
- **Cómo quedó el canal** (hecho en el Plan 4):
  - **Nombre y permisos:** `\\.\pipe\FABX`, solo local. Dueño: Administradores. SYSTEM y Administradores pueden todo; cualquier usuario con sesión solo leer y escribir, sin derecho a crear instancias. La primera instancia se crea con la marca de "primera instancia": si otro programa ya tenía el nombre, el servicio lo ve y lo dice en el historial.
  - **El servicio siempre tiene una instancia libre** esperando, y crea la siguiente antes de atender a quien se conecta; así nadie le quita el nombre entre medias. Si el nombre se pierde, lo avisa y reintenta.
  - **Límites:** como mucho 16 instancias. Cada programa cliente (por PID) puede tener 4 conexiones abiertas; una más recibe una negativa corta al momento. Las esperas largas del estado (hasta 25 s) tienen tope por cliente (2) y en total (10), para que nunca ocupen todas las instancias. La petición se lee en 5 s como máximo, y cada mensaje pesa 1 MiB como máximo. Una petición y una respuesta por conexión.
  - **Carpeta de confianza:** la del ejecutable del servicio. Solo SYSTEM, Administradores y TrustedInstaller pueden escribir en ella, en su carpeta padre y en todo lo que contiene, y todo es de uno de los tres como dueño (ser dueño también deja cambiar permisos, así que no basta mirar quién puede escribir). Un enlace o junction dentro cuenta como no seguro. Si no se cumple, el servicio no acepta a nadie y lo dice en el historial.
  - **Quién es cada cliente** lo lee el servicio de la propia conexión (programa, sesión de Windows, si su token está elevado); nunca lo que dice el mensaje. Solo valen `FABX.Tray.exe` y `FABX.Approve.exe` de la carpeta de confianza. Hay dos niveles:
    - `Tray`: la bandeja, y el ayudante si no está elevado. Puede ver el estado y el historial y tomar las decisiones que **bloquean o quitan permisos**: Cerrar y quitar una aprobación.
    - `Elevated`: solo `FABX.Approve.exe` con el token elevado. Es el único que puede las decisiones que **dejan pasar algo**: Es mío y Confío (reanudar un grupo congelado y recordarlo). Hasta la 0.4.0 estaban también las de la antigua cuarentena de internet (§5.4).
  - **Cada bandeja solo ve su sesión:** el nivel `Tray` solo ve y decide lo que pasó en su propia sesión de Windows; `Elevated` lo ve todo. El historial y las aprobaciones se ven desde la bandeja de cualquier usuario (ver "Riesgos aceptados").
  - **El cliente también comprueba al servidor:** antes de enviar nada, la bandeja y el ayudante miran que el otro extremo del canal es el `FABX.Service.exe` de su carpeta y que el canal es de SYSTEM o de Administradores. Un servidor falso, o un `FABX.Service.exe` copiado y lanzado por el usuario, no recibe nada.
    - **Arreglado en la 0.3.1:** para saber qué programa sirve el canal, el cliente abría ese proceso, y Windows no deja a un usuario normal abrir un proceso que corre como SYSTEM. Así, en todas las instalaciones reales, la bandeja tomaba al propio servicio de FABX por un impostor ("otro programa ocupa el canal de FABX") y nunca conectaba: por eso no salían los avisos para aprobar (lo de Radmin). En el CI no se veía porque sus clientes corren como administrador. Ahora, si el proceso no se puede abrir, el cliente pregunta al gestor de servicios de Windows si ese proceso es el del servicio `FABX` y qué programa ejecuta (un usuario normal puede preguntarlo, y solo un administrador puede cambiar la respuesta). La comprobación del dueño del canal sigue igual.
- **El ayudante de aprobaciones** (`FABX.Approve.exe`, hecho en el Plan 4). La bandeja lo lanza con la acción y el id; la bandeja no lleva nada más.
  1. Sale el aviso de Windows (UAC), en el escritorio seguro.
  2. Después el ayudante abre **su propia ventana**, que una app sin elevar no puede pulsar. Muestra el programa: nombre, ruta, firmante (solo si la firma es válida: una firma inválida nunca enseña el nombre que dice tener), SHA-256 y los caracteres ocultos o de control hechos visibles (por ejemplo `[U+202E]`, para que un nombre no se haga pasar por otro).
  3. El botón **Sí** se activa 1 s después de que la ventana esté activa, y otra vez tras cada reactivación. Enter, Esc y cerrar la ventana cancelan. El botón resaltado nunca es una aprobación.
  4. Solo hay **un ayudante a la vez**: un segundo avisa "ya hay una confirmación abierta" y sale.
  5. **La petición lleva la ruta que se mostró.** Si el programa cambió de ruta mientras tanto, el servicio rechaza la aprobación ("ha cambiado") y el usuario vuelve a abrir la confirmación: se aprueba lo que se ve.
  6. Si algo falla, no se envía nada y la ventana lo dice.
- **Riesgos aceptados** (Plan 4):
  - Un programa del usuario puede dibujar una ventana transparente, siempre encima, sobre la del ayudante para tapar lo que dice. Solo un escritorio seguro lo evitaría. Quedan el aviso de UAC (que nombra `FABX.Approve.exe`) y el segundo de espera del botón Sí.
  - **Perfilador de .NET (`COR_PROFILER`): riesgo mitigado en parte, no cerrado.** Código que corre como el usuario puede escribir `COR_ENABLE_PROFILING`, `COR_PROFILER` y `COR_PROFILER_PATH` en `HKCU\Environment` una sola vez; la próxima vez que el usuario acepte, legítimamente, el UAC de `FABX.Approve.exe`, esa DLL se carga dentro del ayudante ya elevado (antes de `Main`) y puede aprobarse a sí misma. Hecho:
    - El ayudante se niega (mensaje con el tema, código 2) si en su entorno hay `COR_ENABLE_PROFILING`, alguna `COR_PROFILER*` o alguna `COMPlus_*`. No cubre una DLL que ya se cargó.
    - (Plan 5) El servicio comprueba los módulos del ayudante cada vez que un cliente elevado pide algo que solo el nivel elevado puede hacer (liberar un grupo), sin caché: lee los módulos cargados (`EnumProcessModulesEx` con `LIST_MODULES_ALL`) y rechaza ("el ayudante tiene cargado código de fuera de Windows y de FABX") si alguno está en una carpeta donde un usuario estándar puede escribir (salvo la carpeta de confianza de FABX), si no se puede leer su ruta o enumerar los módulos, o si el pid ya no es el del cliente. Windows y Program Files son buenos, así que lectores de pantalla e IME instalados allí siguen funcionando. Al rechazar, las dos primeras rutas ofensoras van al historial.
    - **Qué frena y qué no.** Frena una carga ingenua: un perfilador o una DLL plantada que no se esconde (por ejemplo, una que habla con el canal desde su inicio) y el plantado de DLL fantasma. **No frena una carga dirigida:** una DLL puede borrarse de las listas del cargador (no aparecería en la enumeración) o vivir en una carpeta de Program Files con permisos laxos. Además, el perfilador ya corre dentro de un proceso elevado, así que ese malware ya tiene derechos de administrador, y FABX no protege contra malware con administrador (§2).
    - **Para la 0.1.0 se queda como está, documentado** (Claude lo propuso el 2026-12-14 y el usuario no lo objetó). La solución real queda para una versión posterior: un lanzador nativo que quite las variables `COR_*` y `COMPlus_*` antes de que arranque el CLR, o una ventana de confirmación que lance el servicio con un entorno limpio. El servicio no lee el bloque de entorno del cliente (no hay forma sencilla y segura de hacerlo).
  - **Los programas de FABX no se congelan al arrancar** (Plan 5): `FABX.Approve.exe`, `FABX.Tray.exe` y `FABX.Service.exe` de su carpeta protegida (§5.4) no caen en la regla de "sin firma y elevado". Sin esto, el servicio instalado congelaría al ayudante en cada aprobación. Solo cuenta el arranque.
  - FABX es una protección para todo el PC, no por usuario. El historial y la lista de aprobaciones los ve la bandeja de cualquier usuario del PC (rutas de programas de otros), y cualquiera puede quitar una aprobación. Quitar una aprobación solo quita permisos. La exportación del historial cambia los nombres de usuario por `%USERNAME%`.
  - Una bandeja secuestrada (o cuatro procesos con su nombre) puede ocupar las instancias del canal y dejar sin servicio a las demás bandejas mientras dure. Falla seguro: el servicio sigue protegiendo y solo se pierde el aviso. Quien puede hacerlo ya puede cerrar la bandeja.
- **Instalador MSI** (WiX Toolset 5.0.2), un `.msi` por idioma (español e inglés). Al desinstalar llama al servicio para deshacer todo. Cómo quedó: §5.7.
- **Programa de prueba "ladrón falso"** (inofensivo, en el repo y en las versiones; solo en el zip, no dentro del `.msi`): abre cebos y un archivo de prueba vigilado (creado por la propia prueba, nunca datos reales) e intenta conectar a `192.0.2.1`, una dirección reservada para documentación que no lleva a ningún sitio. Si el firewall lo bloquea, la conexión falla al instante con "acceso denegado", así se comprueba la capa 3 sin contactar con nadie. Es la única pieza que intenta una conexión.

Lenguaje: **C# sobre .NET Framework 4.8.1** (ya viene en Windows 11 22H2+: sin runtime que instalar, ejecutables pequeños, pocos falsos positivos). Se compila con el SDK moderno de .NET; las funciones de C# que .NET Framework no soporta se evitan o se cubren con paquetes oficiales. Compilación determinista con SDK fijado. Dependencias mínimas y solo oficiales de Microsoft (p. ej. `Microsoft.Diagnostics.Tracing.TraceEvent` para ETW).

### 5.2 Capa 1 — Cebos

- Archivos y carpetas falsos donde buscan los ladrones: navegadores que el usuario no tiene, carteras de cripto, Telegram, Steam, FileZilla, archivos tipo `contraseñas.txt` (ocultos y de sistema en el escritorio para no ensuciar: el Explorador esconde los archivos de sistema aunque el usuario muestre los ocultos; los ladrones los ven igual), etc. Contenido con formato plausible, nunca datos válidos.
- **Regla de oro:** un cebo nunca sustituye, mezcla ni modifica datos reales. Solo se crea donde la aplicación real **no existe**. Excepción a validar: un perfil falso dentro de `User Data` de un navegador instalado (para que el ladrón tropiece con él primero) solo si su nombre no coincide con los patrones de perfil del navegador (`Default`, `Profile N`, `Guest Profile`, `System Profile`…) **y** una prueba demuestra que el navegador lo ignora (no lo muestra, no lo repara, no lo sincroniza). Si hay cualquier duda, no se pone.
- **La lista de rutas va en un JSON aparte, no como textos dentro del ejecutable**: los antivirus buscan ejecutables que contienen la lista de rutas de carteras y navegadores típica de los ladrones.
- **Detección (actualizado tras `docs/viabilidad.md`):** ETW de archivos (eventos de apertura del núcleo, sesión ETW privada del servicio): dice qué proceso abrió cada cebo en ~35 ms (p95 67 ms), cuesta ~0,1 % de CPU y **no requiere cambiar la directiva de auditoría**. En el momento del evento se capturan ruta, hash y firma del proceso (el PID puede desaparecer o reutilizarse). La auditoría de Windows (SACL + 4656/4663) se descartó como detector principal: sus eventos tardan ~1 s en ser legibles y no se escriben hasta que la apertura termina.
- **Retención con oplock (validada):** en cada cebo el servicio mantiene un oplock exclusivo. Cualquier apertura que pida leer datos lo rompe y queda en espera; en ese hueco ETW identifica al lector (~56 ms) y se le congela **antes de que lea**: 30 de 30 en las pruebas. Tiempo máximo de retención corto (≈1,5 s); pase lo que pase, se libera y se vuelve a armar (reintentando mientras haya otro handle abierto). Las aperturas que solo piden atributos no lo rompen.
- **Cualquier** proceso que abra un cebo es sospechoso. Excepciones mínimas que solo se registran: el propio servicio, Defender (`MsMpEng.exe`) y el indexador de Windows.
- **Solo es cebo lo que FABX creó** (añadido en el Plan 2): un archivo en la ruta de un cebo solo se vigila como cebo si está en el inventario del estado con el mismo hash. Si hay otro archivo (una cartera real, o el cebo fue sustituido) se deja en paz y se apunta en el historial: tratarlo como cebo congelaría a su propia aplicación.
- **Cómo se crean** (hecho en el Plan 3). Cada cebo del JSON tiene:
  - una **raíz**: la carpeta más alta que crea FABX (por ejemplo `{AppData}\Exodus`); sin raíz, la carpeta del cebo ya tiene que existir y solo se crea el archivo;
  - unas **marcas** de la aplicación real: rutas que, si existen, indican que está instalada (por ejemplo `{LocalAppData}\exodus`);
  - los **dueños**, si se conoce el firmante de la aplicación real;
  - el **contenido**: una base de datos SQLite vacía y válida, texto con una plantilla del JSON (`{rand}` son 12 letras o dígitos al azar) o bytes al azar. Cada archivo es distinto.

  Se crea solo si no existen ni la raíz ni ninguna marca, nunca encima de un archivo y nunca a través de un junction o enlace. El servicio corre como SYSTEM en carpetas que controla el usuario, así que cada carpeta y el archivo se crean relativos al handle de su carpeta padre ya comprobada, y se verifica la ruta final de lo creado. Nunca se crean las carpetas del perfil (`AppData\Roaming`…). Todo lo creado va al inventario, el archivo con su SHA-256. Un perfil donde no se puede escribir se salta y se anota; los demás reciben sus cebos.
- **Retirada automática** (hecho en el Plan 3). Cuando aparece la aplicación real, su cebo se retira:
  - si arranca un programa desde una de sus marcas o desde la raíz, antes de decidir sobre ese programa;
  - si el dueño (firmante + ejecutable) abre el cebo: se registra y se retira; solo está congelado mientras se le identifica;
  - si alguien abre el cebo cuando en su raíz ya hay archivos que no creó FABX: la aplicación real ya hizo suya la carpeta (por ejemplo, una cartera portátil cuyo firmante FABX no conoce), así que el cebo se retira y no se congela a nadie;
  - en la autocomprobación, si en la raíz hay una marca o archivos que no creó FABX.

  Solo se borra lo que sigue igual que en el inventario: el archivo con el mismo hash y las carpetas vacías, abriéndolos sin seguir enlaces y borrando por ese mismo handle. Los archivos de la aplicación real nunca se tocan. Un cebo que está abierto en ese momento se reintenta más tarde. `FABX.Service.exe --retire-decoys` los retira todos (con el servicio parado).
- **Riesgo aceptado:** un ladrón que conozca FABX podría arrancar desde la carpeta de una aplicación para que se retire su cebo. Las capas 2 y 3 siguen ahí.
- **Perfil falso dentro de `User Data`:** el mecanismo lo permite (la raíz sería la carpeta del perfil falso), pero no se distribuye hasta mirar una vez el selector de perfiles con el navegador visible, en la prueba en el PC del usuario.
- **Congelar primero, identificar después** (añadido en el Plan 2): al abrir un cebo, el lector se congela antes de calcular su hash y su firma (con un programa de 1 GB eso tarda más que la retención del oplock) y se reanuda si la decisión lo permite. No se hace con los procesos protegidos de Windows de la lista que nunca se congela.

### 5.3 Capa 2 — Guardia de archivos reales

- Se vigilan con ETW de archivos (sin tocar su contenido ni sus permisos) los archivos secretos reales: datos de inicio de sesión, `Local State` y cookies de navegadores Chromium (Chrome, Edge, Brave, Opera, Vivaldi…) y Firefox; almacenamiento local de Discord; sesión/cookie de Roblox; Telegram; carteras instaladas.
- **Dueños legítimos** por **editor de la firma + nombre del ejecutable**, no por ruta (las apps cambian de carpeta en cada versión): p. ej. `chrome.exe` firmado por Google LLC, `msedge.exe` por Microsoft, `Discord.exe` por Discord Inc., el cliente de Roblox por Roblox Corporation. La tabla de dueños va en el JSON y se actualiza con cada versión del programa. Si lo abre otro proceso → se congela y se pregunta.
- **Los programas de Microsoft no son dueños por defecto** (un ladrón puede usar `powershell`, `cmd`, `robocopy`, `rundll32`, `mshta`…): también se congelan. Lista corta de procesos del sistema que solo se registran (Defender, indexador…).
- **Nunca se congela** un proceso crítico de Windows (`csrss`, `lsass`, `winlogon`, `services`, `System`…) ni `explorer.exe`: solo se avisa.
- **Navegador lanzado de forma rara** (hecho en el Plan 3). Es la técnica típica para robar cookies.
  - Qué cuenta: abierto con depuración remota u oculto (`--remote-debugging-port`, `--remote-debugging-pipe`, `--headless`, `--marionette`), como interruptor de verdad en su línea de órdenes: se separa como lo hace Windows, y vale cualquier prefijo que acepte Chromium (`--`, `-` o `/`). Los procesos hijos del propio navegador (con un interruptor `type`) nunca cuentan; un texto como "--type=" dentro de una dirección no es un interruptor.
  - Qué se hace: se congelan el navegador, el programa que lo lanzó y el árbol de ese programa. Nunca se congela `explorer.exe` real, FABX ni un proceso de la lista que nunca se congela.
  - Excepciones: si el padre está aprobado para depurar navegadores, solo se registra. En el aprendizaje, o con el congelado sin activar, solo se avisa, salvo que el padre esté sin internet (eso es capa 3).
  - Además, un navegador abierto con normalidad por un programa sin internet también se congela. (Cambio respecto al diseño inicial, que decía "padre sin firmar": así, cualquier programa sin firmar que abriera un enlace congelaría el navegador.)
- **Limitación aceptada:** el aviso llega 35–70 ms después de abrir, así que el ladrón puede haber leído el archivo antes de quedar congelado. Por eso existe la capa 3.
- **Retención de archivos reales** (hecho en el Plan 3). Muchos ladrones cierran el navegador antes de robar.
  - Mientras ningún proceso con el ejecutable de su dueño está abierto, los archivos vigilados con ruta exacta se retienen con oplock, como los cebos, y el lector se congela antes de leer: queda congelado mientras se le identifica, salvo que tenga el nombre del ejecutable del dueño (el navegador no debe esperar).
  - Cuando arranca el dueño (se ve en ETW antes de identificarlo) o lo abre, se sueltan al momento. Cinco segundos después de cerrarse se vuelven a retener.
  - Un programa con el nombre del dueño que no es el dueño (un `chrome.exe` sin firmar) deja de contar como el dueño abierto en cuanto se le identifica: los archivos se vuelven a retener antes de soltarlo (un programa nuevo de una carpeta del usuario está congelado mientras se le identifica).
  - Si varios usuarios tienen el mismo navegador, que esté abierto el de uno basta para no retener los archivos de ninguno: se protege menos, pero nunca se bloquea al navegador.
  - Se puede desactivar con `holdRealFiles` en el JSON.

### 5.4 Capa 3 — Navegadores manejados (desde la 0.3.0; hasta la 0.2.0, cuarentena de internet)

**Cambio de la 0.3.0** (pedido por el usuario el 2026-12-18: "no quiero que evite todo lo que instalo sino que si me llegan a robar esto lo evite"). La 0.2.0 bloqueaba por precaución: dejaba sin internet a todo programa nuevo sin firma de una carpeta del usuario y congelaba a todo programa sin firma que arrancaba como administrador. En el PC del usuario congeló 13 veces el instalador de Radmin VPN (Inno Setup descomprime en `Temp` su motor sin firma y lo ejecuta como administrador; la ventana para aprobarlo se quedó detrás del instalador) y dejó sin internet a BatteryHub, un programa de Riot, Pronterface y el anti-trampas de Fortnite. Desde la 0.3.0:
- **FABX no se mete en lo que instalas ni en lo que ejecutas.** Arrancar un programa, firmado o no, como usuario o como administrador, no tiene consecuencias: como mucho, una línea en el historial (programa sin firma ejecutado como administrador). Única espera: un programa de una carpeta del usuario con el nombre de la aplicación dueña de un archivo vigilado (`chrome.exe`, `Discord.exe`…) se congela mientras se identifica (milisegundos), como antes: su arranque suelta al momento los archivos de esa aplicación y, si resulta ser un impostor, se vuelven a retener antes de que siga.
- **Actúa cuando algo toca tus secretos** (capas 1 y 2) **o maneja tu navegador para robar cookies**, y lo hace **desde el primer día**, sin periodo de aprendizaje (§5.5):
  - **Programa sospechoso** = sin firma válida (sin firmar, firma inválida o ilegible) **o** un intérprete o herramienta que ejecuta o copia lo que se le pida aunque esté firmado (`scriptHosts`: PowerShell, cmd, wscript, mshta, rundll32, Python, Node, esentutl, xcopy, robocopy, tar, AutoIt…). Los ladrones de información casi nunca van firmados, y los que usan herramientas firmadas de Windows pasan por estas.
  - Un programa sospechoso que abre un cebo o un archivo vigilado que no es suyo **se congela** antes de leer nada (§5.2, §5.3) y salta la ventana de alarma (§5.6).
  - Un programa **firmado** que no es un intérprete y hace lo mismo **solo avisa**, sin congelar: Edge importando las contraseñas de Chrome o un programa de copias de seguridad no se rompen. El mismo aviso del mismo programa sobre el mismo archivo sale como mucho una vez al día (se guarda en memoria); el resto va al historial.
  - **Navegador manejado para robar cookies** (abierto con depuración remota u oculto, §5.3): si quien lo lanzó es sospechoso, o no se sabe quién fue, se congelan los dos; si lo lanzó un programa firmado (un editor de código, una herramienta de pruebas), solo avisa.
- **Lo que se quitó:** la cuarentena de internet por precaución, la congelación de programas sin firma que arrancan como administrador y el periodo de aprendizaje. **Riesgo aceptado:** un ladrón sin firma que no toque ningún cebo ni archivo vigilado (uno que solo saque capturas o documentos) ya no se queda sin internet por precaución; FABX protege contraseñas, cookies, sesiones y carteras, no todo. Un ladrón firmado con un certificado robado que no use un intérprete solo provoca un aviso.
- **Al actualizar desde la 0.2.0**, el servicio quita al arrancar todas las reglas del firewall que había creado, con una línea en el historial por cada programa que vuelve a tener internet, y reanuda los programas sin firma que había congelado por ejecutarse como administrador. Los ladrones que tenía congelados por tocar cebos o archivos vigilados siguen congelados hasta que el usuario decida. Si una regla no se puede quitar en ese momento, la autocomprobación lo reintenta.
- **La retención de un cebo o archivo vigilado solo la termina la apertura de quien la provocó** (0.3.0). FABX no puede preguntar a Windows quién rompió el oplock: lo sabe por el evento ETW de esa apertura. Hasta ahora, cualquier apertura del mismo archivo atendida durante la retención la soltaba, también la de un programa que había mirado el archivo un momento antes; así, en el CI, un ladrón de prueba leyó el cebo y se fue antes de que FABX lo congelara. Ahora solo cuenta una apertura recibida, como mucho, 50 ms antes de la ruptura (`HoldSignals`); si no llega, la retención acaba a su tiempo, como siempre.
- **Endurecido en la 0.4.0** (a partir de una revisión de otra IA que el usuario pidió, comprobada contra el código):
  - **Nadie despierta a un congelado.** `NtSuspendProcess` lo puede deshacer cualquier programa del mismo usuario. Un vigilante comprueba cada 250 ms, mientras haya grupos congelados, que siguen congelados (salvo los que FABX está decidiendo o soltando); si uno corre otra vez, alguien lo despertó, que es prueba de malicia: se cierra el grupo entero, el archivo del culpable va a la cuarentena (como con "Cerrar y poner en cuarentena") y la bandeja lo avisa ("Otro programa intentó descongelar a…"). Antes de actuar mira otra vez a los 25 ms; un proceso que ya no existe o que no se puede leer cuenta como congelado.
  - **El ladrón pillado pierde internet al congelarse**, no por precaución: así, aunque alguien lo despierte o tuviera una conexión abierta de antes, no puede enviar. Si es su propio programa en una carpeta del usuario, una regla del firewall (grupo `FABX`) para su ruta mientras el grupo siga pendiente; se quita cuando el grupo termina, salvo que otro grupo pendiente bloquee la misma ruta, y la limpieza de cada arranque respeta las de los grupos pendientes. Si es un programa que comparte todo el PC (un navegador, un intérprete, uno de una carpeta de administradores), solo se cortan las conexiones de ese proceso: una regla por ruta dejaría sin internet a todas sus copias.
  - **Congelar comprueba que es el mismo proceso** (PID y hora de inicio, en el mismo handle), como ya hacían reanudar y cerrar.
  - **Cebos menos reconocibles:** el código es público, así que las frases fijas los delataban. Cada cebo puede tener varias versiones (`texts`) y se elige una al azar; hay marcadores `{unix}`, `{date}` y `{n}` además de `{rand}`; y cada cebo nace con una fecha antigua creíble (entre 60 y 900 días atrás; sus carpetas, un poco antes). Al actualizar, los cebos de antes se retiran y se vuelven a plantar una vez (`decoyGeneration` 2 en el estado).
  - **Ya no se identifica cada programa que arranca:** solo los navegadores, los que tienen el nombre de la aplicación de un archivo vigilado y los hijos de un congelado. El resto no se calcula (ni hash ni firma), y ahorra la mayor parte de la CPU que usaba FABX.
- **Endurecido en la 0.5.0:**
  - **Da igual cómo se escriba la ruta.** NTFS admite el nombre del flujo dentro de la ruta: `cartera.dat::$DATA`, `carpeta::$INDEX_ALLOCATION\cartera.dat` y `carpeta:$I30:$INDEX_ALLOCATION\cartera.dat` leen el mismo archivo, y ETW las cuenta tal como las escribió el programa; hasta la 0.4.0 FABX no las reconocía y el oplock las dejaba pasar al acabar su tiempo. Ahora se quita el flujo antes de comparar. Se midió en el CI cada forma conocida de abrir un archivo que tiene un usuario normal (nombre corto 8.3, `\\?\`, volumen por GUID, `GLOBALROOT`, junction, enlace simbólico, unidad `subst`, nombre relativo a una carpeta, número de archivo, enlace duro hecho por el propio ladrón): todas las demás llegan ya con la ruta normal y hay un test por cada una. Otro flujo del archivo (`:Zone.Identifier`, la marca de "descargado de internet") no es su contenido y no cuenta.
  - **Un ladrón enorme no entretiene a FABX mientras otro roba.** Identificar un programa (hash y firma) de 1 GB tarda segundos, y se hacía en el mismo hilo que recibe las aperturas: las demás esperaban y su retención (1,5 s) se acababa. Ahora ese hilo solo congela, que es inmediato, y cuatro hilos aparte identifican y deciden.
    - Lo mismo con un programa que se hace pasar por una aplicación: un falso `chrome.exe` de una carpeta del usuario se congela en cuanto arranca, antes de soltar los archivos de Chrome, aunque FABX esté examinando otro programa.
    - Un mismo programa ocupa solo uno de los cuatro hilos, abra los archivos que abra, y la retención de un archivo no acaba mientras quede sin decidir una apertura que pudo provocarla (`HoldSignals`).
  - **Un navegador manejado no se puede esconder** en su línea de órdenes: ni con un espacio delante de `--remote-debugging-port`, ni con un `--type` vacío, ni con un `--type=…` después de `--`, ni con un `--type=…` en Firefox (que no tiene ese interruptor). Lo encontraron las pruebas con entradas al azar.
  - **Datos dañados:** un `state.json` o un `fabx.json` cortado a la mitad se daba por bueno y perdía en silencio lo que faltaba (programas congelados, cebos); ahora cuenta como dañado: se guarda una copia y se dice. Un estado o un mensaje con bytes rotos no tira el servicio, y una línea del historial cortada por un apagón no se lleva la siguiente.
  - **El canal no rechaza a la bandeja sin motivo:** una conexión que ya se estaba cerrando contaba todavía para el límite de cuatro. Y un historial con líneas muy largas se recorta por lo más antiguo en vez de no enseñarse.
  - **La cuarentena de internet por precaución ya no está en el código** (se dejó de usar en la 0.3.0): operaciones del canal, avisos, pestaña del historial y confirmaciones. Queda solo lo que necesita una instalación 0.2.x para recuperar su internet al actualizar, y la regla del ladrón pillado (0.4.0).
  - **Los motivos salen en el idioma de la ventana.** El motor y el servicio guardan un código y sus datos (`Reasons`), y cada ventana los escribe en español o en inglés; el historial antiguo, que solo tiene el texto, se muestra como estaba. El instalador en inglés pregunta en inglés.
- **Endurecido en la 0.5.1** (a partir de otra revisión de una IA que el usuario pidió, comprobada contra el código):
  - **Con la aplicación abierta también se congela antes de examinar.** Con Chrome abierto sus archivos no se retienen, y FABX identificaba al lector (hash y firma) antes de congelarlo: uno inflado a 1 GB corría varios segundos con las cookies en la mano y con internet. Ahora el hilo que recibe las aperturas lo congela al momento si FABX no lo conoce y está en una carpeta donde puede escribir el usuario, o si es un intérprete; si ya lo conoce, solo si se iba a congelar por esa apertura. Así un programa de copias firmado se para una vez, mientras se identifica, y no en cada archivo. Lo de las carpetas de administradores (el propio Chrome, un antivirus, un servicio de copias) se identifica sin pararlo.
  - **El vigilante de congelados casi no gasta CPU.** Cada 250 ms recorría todos los hilos del PC una vez por cada congelado. Medido con 7.400 hilos y 1, 5 y 10 congelados: 17 %, 83 % y 156 % de un núcleo; ahora, alrededor del 1,5 % en los tres casos. Un proceso congelado no gasta CPU, así que solo se miran los hilos (una vez para todos) si alguno ha gastado ciclos desde la última vez y, por si acaso, cada 5 s.
  - **La regla de internet de un ladrón despertado sobrevive a un reinicio.** Si su archivo no se puede mover, la regla se queda, pero el estado no lo decía y la limpieza del arranque la quitaba por suelta. Ahora se guarda (`keptBlocks`, ruta y hash) y termina cuando el archivo ya no está o es otro (lo mira la autocomprobación), o cuando el usuario dice "Es mío" al mismo programa.
- **Endurecido en la 0.6.0** (lo encontró una prueba que falló una vez en GitHub):
  - **Congelado de verdad, también los hilos nuevos.** `NtSuspendProcess` para los hilos que el programa tiene en ese momento. Si todos los hilos de trabajo de su *thread pool* estaban ocupados, Windows le crea otros para lo pendiente, y esos corrían. Medido: un programa así, congelado, empezó 42 tareas más en 4 segundos. Además, el vigilante tomaba un hilo en marcha por "alguien lo ha despertado" y cerraba el programa, aunque fuera del usuario y esperase su decisión (desde la 0.4.0).
  - Ahora se añade a la suspensión un *objeto de cambio de estado* de Windows 11 (`NtCreateProcessStateChange`, `FreezeHold`): mientras FABX lo tiene abierto, el proceso no corre ni con hilos nuevos ni aunque otro programa llame a `NtResumeProcess`. Cuesta 9 µs. La suspensión de siempre se queda, porque el objeto termina con el servicio y ella no: al volver, el vigilante lo toma otra vez y para los hilos que hayan nacido entretanto. Son funciones de `ntdll` sin documentar, como `NtSuspendProcess`; si no existieran, queda la suspensión.
  - **Despertado es otra cosa:** que los hilos que estaban parados ya no lo estén. El vigilante guarda cuáles son y mira sus contadores en cada vuelta (sin recorrer los del PC). El intento de despertar a un ladrón ya no lo despierta, pero sigue siendo prueba de malicia: se cierra igual.
- Se mantiene: los hijos de un programa en cuarentena (de versiones anteriores) se congelan si son un intérprete o un navegador; el mecanismo de reglas del grupo `FABX` sigue ahí para quitar las que quedaban.

**Cómo era hasta la 0.2.0** (retirado; se deja para entender las decisiones de antes):

- El servicio ve cada proceso nuevo casi al instante (ETW de procesos) y decide:
  - **Firmado válidamente** → no se toca.
  - **Sin firmar (o firma inválida), ejecutado desde una carpeta escribible por el usuario** (cualquier ruta bajo `C:\Users`, `Temp`, unidades USB) **y no aprobado** → se congela un instante con todo su árbol de procesos, se crea una regla de Windows Firewall que **bloquea toda su salida a otras máquinas** (IPv4 e IPv6, todos los perfiles de red), y se reanuda. Corre normal, pero sin internet.
  - Los programas instalados en `Program Files` (solo escribible por administradores) no entran en cuarentena aunque no estén firmados.
- Aviso no bloqueante en la bandeja: *"‹programa› es nuevo y no está firmado. Lo he dejado sin internet."* Botones **Permitir internet** (con confirmación de Windows, §5.1), **Mantener bloqueado**, **Cerrar programa**.
- Las aprobaciones se guardan por **hash**: si el archivo cambia, se vuelve a bloquear y a preguntar. Para programas sin firmar que se actualizan solos, opción avanzada "Permitir siempre esta carpeta".
- **Cómo quedó** (hecho en el Plan 4):
  - **Un aviso por programa**, aunque arranque desde varias rutas: se agrupa por hash y guarda todas las rutas donde se vio. Permitir o cerrar actúa sobre todas.
  - **"Mantener bloqueado" se recuerda:** el aviso queda en la lista como atendido y no vuelve a saltar. Se sigue pudiendo permitir desde la lista.
  - **"Permitir siempre esta carpeta" solo para la carpeta de una aplicación dentro del `AppData` de un perfil** (`Local`, `Roaming` o `LocalLow`, y la carpeta de la aplicación o más abajo). Nunca `Temp`, nunca `Local\Programs` en sí (una aplicación dentro sí), nada de Microsoft (ni su `Startup`) ni `Local\Packages`, nunca OneDrive, y nada fuera de `AppData` (`ProgramData`, `Public`, Escritorio, Descargas, la raíz de una unidad). Una aplicación instalada en otro sitio solo se aprueba programa a programa. Es una lista de lo permitido y no de lo prohibido porque una lista de lo prohibido no cubre carpetas movidas ni `Public` o `ProgramData`.
  - **Cerrar un programa solo afecta a su sesión:** si el mismo programa corre en la sesión de otro usuario, el aviso se queda allí hasta que ese usuario decida.
  - Permitir internet es con el ayudante elevado y con la ruta mostrada (§5.1).
- Hay una ventana de milisegundos entre que el proceso nace y se congela (sin driver no se puede evitar). Se acepta: un ladrón necesita bastante más tiempo para reunir los datos antes de enviarlos. Para que sea de milisegundos y no de segundos, un programa nuevo de una carpeta escribible se congela en cuanto se ve, antes de calcular su hash y su firma (con un ejecutable inflado de 1 GB eso tarda segundos), y se reanuda si resulta firmado o aprobado. Uno que ya resultó bien no se vuelve a congelar mientras no cambie su tamaño ni su fecha de escritura; aun así, cada arranque se identifica y se decide.
- **Hijos de un programa en cuarentena** (`powershell`, `curl`, `cmd`, o ejecutables del sistema usados para camuflarse como `RegAsm`/`MSBuild`): se congelan y se pregunta, porque no se puede bloquear por ruta un programa de Windows sin afectar a todos.
- Una regla nueva no corta conexiones ya abiertas: el servicio las corta activamente cuando puede (IPv4). Como el proceso se congela al nacer, casi nunca habrá conexiones previas.
- Las reglas propias se limpian cuando el ejecutable ya no existe: si falta en dos autocomprobaciones seguidas y ningún proceso en cuarentena arrancado desde esa ruta sigue vivo (un programa puede renombrar o borrar su propio ejecutable para perder la regla).
- **Cómo quedó** (Plan 3):
  - Una regla de salida por ruta en el grupo `FABX`, que bloquea todos los protocolos en todos los perfiles. FABX solo lee, crea o borra reglas de su grupo, y nunca enciende ni apaga el firewall.
  - Congelar durante la regla: al nacer el árbol es solo él, así que se congela el programa, se crea la regla y se reanuda. Si ya estaba congelado (sin firmar y como administrador), sigue congelado.
  - Si el firewall está apagado en algún perfil activo, o una directiva de grupo ignora las reglas locales, la regla se crea igual y el aviso dice que ese programa sigue con internet; lo mismo si la regla no se pudo crear. Solo una regla que se aplica se describe como "sin internet". Si el firewall deja de aplicar las reglas más tarde, la autocomprobación lo avisa una vez, y también cuando vuelve.
- **Programa sin firmar que arranca con permisos de administrador:** se congela al nacer y aviso grande: *"Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?"* **Cerrarlo** / **Confío** (con confirmación de Windows; sigue sin internet salvo que también se permita). Si el usuario confía, ese riesgo es suyo y se le dice. **Excepción:** `FABX.Approve.exe`, `FABX.Tray.exe` y `FABX.Service.exe` de la carpeta de confianza de FABX (la de su propio ejecutable, solo escribible por administradores, la misma comprobación que el canal de la bandeja) nunca se congelan al arrancar; si la carpeta no es segura no hay excepción. Solo cuenta el arranque: si uno de ellos abre un cebo o un archivo vigilado se decide como siempre. `FABX.FakeStealer.exe` no entra (es la demostración).

### 5.5 Periodo de aprendizaje (retirado en la 0.3.0)

Desde la 0.3.0 no hay periodo de aprendizaje ni hay que activar el congelado: los programas sospechosos se congelan desde el primer día y los firmados solo avisan (§5.4). El aprendizaje existía para no congelar programas legítimos del usuario; ahora eso lo da la firma: un programa firmado que no es un intérprete nunca se congela. `learningDays` (configuración) y `freezingEnabled` (estado) se siguen leyendo para no romper instalaciones antiguas, pero no deciden nada; el estado que ve la bandeja dice siempre que el congelado está activado.

**Hasta la 0.2.0:** los primeros días tras instalar, las capas 1 y 2 **solo avisan** (no congelan) para detectar falsas alarmas con los programas del usuario. La capa 3 funciona desde el primer día (solo afecta a programas nuevos sin firmar, y pregunta), así que durante el aprendizaje un ladrón seguiría sin poder enviar nada. Al acabar, el programa propone activar el congelado. Hasta que el usuario lo acepta (el estado guarda `freezingEnabled`; la bandeja lo propone, hecho en el Plan 4), las capas 1 y 2 siguen solo avisando. La capa 3, incluida la congelación de programas sin firma que arrancan como administrador, no depende de esto.

Cómo queda en la bandeja (hecho en el Plan 4): al acabar el aprendizaje, la bandeja muestra una propuesta para activar el congelado. "Activar" lo activa (es una decisión que bloquea más, no pide UAC). "Más tarde" la vuelve a preguntar pasadas 24 h; si la propuesta se cierra sola sin elegir, también cuenta como "Más tarde". La espera se guarda solo en memoria: si se reinicia la bandeja, vuelve a preguntar. Mientras tanto, el menú del icono sigue ofreciendo activarlo.

### 5.6 Qué ve el usuario cuando salta una alarma

```
────────────────────────────────────────────────  (línea roja)
 He congelado Hack Launcher.exe
 Seguirá congelado hasta que decidas.

 Ruta    C:\Users\…\Downloads\Hack Launcher.exe
 Firma   Sin firmar
 Hora    18:42:07

 Por qué lo he congelado
 Abrió un cebo: contraseñas de Chromium. Es un archivo trampa de FABX que los
 programas normales no buscan. No había datos tuyos.

 Qué buscaba
 Contraseñas guardadas. Con ellas se entra en tus cuentas.

 Qué más sabe hacer
 • Busca tu sesión de Discord.
 • Puede enviar lo que encuentre a un canal de Discord.
 • Se descargó de cdn.discordapp.com.
 Lo sé por lo que lleva escrito dentro; no lo he ejecutado ni enviado a ningún sitio.
────────────────────────────────────────────────
 Ver detalles   [ Es mío, dejarlo seguir ]  [ Cerrar y poner en cuarentena ]
```

- **La explicación** (0.7.0, pedida por el usuario: que la alarma diga por qué se congeló, qué intentó robar y qué hace el programa).
  - **Por qué** y **qué buscaba** se saben al momento, por lo que tocó: qué es ese archivo y para qué le sirve a un ladrón.
  - **Qué más sabe hacer** sale de leer el archivo del programa (`FABX.Core/Analysis`), **sin ejecutarlo y sin enviarlo a ningún sitio**. Lo hace la bandeja, que no tiene privilegios: el archivo es de un desconocido y el servicio no lo abre para esto. Busca palabras que delatan para qué está hecho (`config\rasgos.json`: texto a la vista, con lo que se dice en cada idioma), también dentro de los scripts de un programa hecho con PyInstaller y en el script de un intérprete (`python.exe`, PowerShell…). Además dice si va comprimido u oculto, si está hinchado con datos vacíos y de qué web se descargó (la marca que deja el navegador).
  - **Nunca inventa:** si va comprimido, si el archivo ya no está o ya no es el mismo, lo dice. Que una palabra esté dentro no prueba que se use: por eso dice "sabe" y "puede".
  - **No sirve para decidir.** FABX congela por lo que un programa hace, no por lo que lleva dentro; esto solo se lee de lo que ya está congelado.
  - El hueco de la lista está reservado desde el principio, para que los botones no se muevan cuando llega.
- **Cerrar y poner en cuarentena:** mata el proceso y su árbol, mueve el ejecutable a una carpeta de cuarentena protegida (solo admins, sin permiso de ejecución) y lo registra.
- **Es mío** (con confirmación de Windows): reanuda y lo permite para ese archivo — por editor + nombre si está firmado, por hash si no. Se puede deshacer desde el historial.
- **Reanudar o cerrar es para todo el grupo** (añadido tras las pruebas del Plan 2): el programa y los hijos que se congelaron con él, como su `conhost.exe` (todos están en los pendientes). Si solo se trata el programa, sus hijos se quedan congelados para siempre. Y se reanuda hasta que ningún hilo quede suspendido: si algo lo congeló dos veces, una sola reanudación lo deja congelado.
- Si nadie responde, **sigue congelado**. Si el servicio se reinicia, recupera los pendientes y vuelve a mostrar el aviso.
- **Grupos** (hecho en el Plan 4). Lo que se congela junto es un grupo con tres papeles:
  - el **culpable**: el programa que abrió el cebo o el archivo vigilado;
  - el **lanzador**: el programa que lanzó un navegador raro (el navegador es la víctima y el lanzador es a quien se juzga);
  - los **hijos**: los procesos que se congelaron con ellos (`conhost.exe`, etc.).

  La bandeja muestra un aviso por grupo. Reanudar o cerrar solo actúa sobre procesos que siguen siendo el mismo (mismo PID **y** misma hora de arranque, ±1 s): si el PID lo usa ahora otro programa, ese miembro se da por terminado y nunca se toca. Un miembro vivo que no se pudo cerrar sigue congelado y pendiente.
- **Qué mueve "Cerrar y poner en cuarentena":** cierra todo el grupo y mueve **un** archivo: el ejecutable del culpable (cebo o archivo vigilado) o el del lanzador (navegador raro). Nunca mueve (el programa se cierra igual y el historial dice por qué):
  - un programa de Windows o de `Program Files`: solo se mueve algo de una carpeta donde escribe el usuario;
  - un intérprete de scripts con firma válida (`python.exe`, `node.exe`...): el peligro es el script. Uno con el mismo nombre y sin firma válida sí se mueve;
  - un enlace, un junction o un archivo al que se llega por un enlace (también un nombre corto 8.3 o una unidad `subst`), ni una carpeta;
  - un archivo que cambió desde que se vio (se compara el SHA-256) o que ya no existe;
  - los avisos de otro tipo (programa sin firma como administrador, hijo de un programa en cuarentena): solo se cierran.

  El botón dice "Cerrar y poner en cuarentena" solo cuando se va a mover un archivo, y si no, "Cerrar".
- **La carpeta de cuarentena** está dentro de la del estado (`quarantine`): solo SYSTEM y Administradores, sin permiso de ejecución para nadie. El archivo se abre una vez sin seguir enlaces, se copia con su hash y se borra el original por ese mismo handle; no se cambia ningún permiso del original. Se guarda como `<SHA256>.bin` y se apunta en el estado y en el historial. Si la carpeta falta, es un enlace o tiene dueño ajeno, no se mueve nada.
- **"Es mío" según el tipo:** en un cebo, retira ese cebo (no tenía datos reales). En un archivo vigilado, aprueba el programa para ese archivo (por editor + nombre si está firmado, por hash si no). En un navegador lanzado de forma rara, aprueba al lanzador para depurar navegadores. En un programa sin firma como administrador es "Confío": aprueba solo eso (grupos de la 0.2.0; desde la 0.3.0 ya no se congela por esto). Si un programa no se puede identificar (sin firma válida ni hash) no se recuerda nada y se dice. El grupo se reanuda entero. El botón resaltado de la ventana de confirmación nunca es una aprobación (§5.1).
- **Historial** de los últimos 90 días, visible desde la bandeja de cada usuario (ver riesgos aceptados en §5.1). Exportarlo es siempre decisión del usuario y cambia los nombres de usuario de las rutas por `%USERNAME%`: el de todos los perfiles del PC, también si salen dentro de un motivo. Los nombres se cambian antes de hacer visibles los caracteres ocultos, para que no se escondan nombres con ellos.
- Idiomas: español e inglés (según Windows). Desde la 0.5.0 también los motivos de los avisos y del historial, las preguntas al desinstalar (según el `.msi`) y el ladrón falso.
- **Accesibilidad** (0.5.0):
  - Enter nunca pulsa un botón que deja pasar algo, aunque tenga el foco; Espacio y el ratón, sí.
  - La alarma, la confirmación y los mensajes dicen de qué tratan a un lector de pantalla, y la alarma suena una vez con el sonido de aviso de Windows.
  - Las ventanas crecen con la escala de la pantalla y con el "Tamaño del texto" de Windows, y se desplazan antes que salirse de la pantalla.
  - El control que tiene el teclado lleva un borde grueso. Como en el resto de Windows, sale en cuanto se usa el teclado, o siempre si el usuario lo tiene así en Windows (0.7.0; antes salía siempre).
  - Con el contraste alto de Windows se usan solo sus colores. En los temas propios, el texto tiene un contraste de 4,5:1 como mínimo, y los bordes y el foco, de 3:1; una prueba lo calcula.
  - Los avisos de error no se cierran solos; los demás, a los 20 s o lo que diga Windows si es más, y nunca con el ratón encima.
- **Que el aviso se vea** (0.3.0): la ventana de alarma sale siempre delante de las demás y hace parpadear su botón de la barra de tareas (en la 0.2.0 podía quedarse detrás de la ventana que tenía el foco, como la del instalador de Radmin). Lo que congela FABX en la sesión 0 (servicios, acciones de un instalador que corren como SYSTEM) sale en la bandeja de todos los usuarios con sesión, porque la sesión 0 no tiene bandeja.
- **Icono y ventana principal** (0.2.0, pedido por el usuario el 2026-12-16; el contenido lo eligió Claude):
  - El icono es una **X blanca sobre un cuadrado verde** de esquinas redondeadas: gris si el servicio no responde, con un punto rojo si algo espera una decisión. El mismo dibujo es el icono de los programas, de los accesos directos y de "Aplicaciones instaladas". El color de los botones de todas las ventanas pasa a ser verde.
  - **Doble clic en el icono** (o "Abrir FABX", la primera opción del menú, o el acceso del menú Inicio) abre la ventana principal. El acceso del menú Inicio lleva `--open`: si la bandeja ya está en marcha, le pide que abra su ventana. El de inicio de sesión no lo lleva, así que al entrar en Windows no se abre nada. "Abrir FABX ahora", al final de la instalación, usa el acceso del menú Inicio.
  - Hasta la 0.6.0 la ventana tenía una franja de color con el estado, cuatro tarjetas y la actividad reciente, y el historial se abría en otra ventana.
- **La interfaz** (rehecha en la 0.7.0; el usuario pidió que fuera más profesional y que no pareciera hecha por una IA):
  - **Una sola ventana** con un menú a la izquierda: Estado, Historial, Aprobaciones y Ajustes. Abajo del menú, la versión.
  - **Estado:** una línea con una marca pequeña (verde "Protegido", roja si hay algo congelado, con el botón "Revisar", y gris si el servicio no responde, con qué hacer); qué vigila (archivos reales, archivos trampa y navegadores) y los cinco últimos avisos, los dos como tablas sencillas. Las cifras las da el servicio en su estado (`decoys`, `guardedFiles`); los avisos salen del historial: hora, programa, qué hizo y qué hizo FABX ("Congelado", "Sin congelar", "Cerrado" o "Solo aviso"). Lo que FABX solo apunta para sí mismo no sale aquí.
  - **Historial:** la lista entera, con las mismas columnas y "Exportar…". El motivo completo, la ruta del programa y el archivo que tocó salen al pasar el ratón, y siempre en lo exportado.
  - **Aprobaciones:** los programas que el usuario dejó seguir, y "Quitar aprobación".
  - **Sin internet** (solo está en el menú mientras hay alguno): los programas que FABX cerró porque otro intentó despertarlos y cuyo archivo no pudo mover (§5.4). "Devolver internet" quita su regla; como deja pasar algo, lo confirman Windows (UAC) y el ayudante. Hasta la 0.6.0 solo se veían en el historial.
  - **Ajustes:** el aviso de versiones nuevas (hasta la 0.6.0 estaba en el menú del icono) y los datos de FABX.
  - **Reglas del diseño:** filas con líneas finas en vez de tarjetas; el verde solo significa "protegido" o es el botón principal; el rojo, solo lo congelado o lo que puede hacer daño; ni eslóganes ni datos de relleno. Los iconos del menú son los de Windows (`Segoe Fluent Icons`); si no están, salen solo las palabras.
  - **La alarma** dice primero qué programa es, y después los datos para reconocerlo y la explicación. Solo dice que no había datos del usuario cuando es seguro: en un cebo. Los botones van abajo, en una barra, con el principal (cerrar) en la esquina.
  - La ventana no decide nada por sí misma: sus botones abren las ventanas de siempre (avisos, confirmaciones con UAC) o se lo piden al servicio.

### 5.7 Instalar, mantenerse y desinstalar

Cómo quedó (Plan 5).

**Instalar**
- **Por equipo, en `C:\Program Files\FABX`.** La carpeta no se puede cambiar: hereda los permisos de Program Files (solo administradores escriben), y la bandeja solo se fía de una carpeta así (§5.1). Pide administrador (UAC).
- **Un `.msi` por idioma** (`FABX-<versión>-x64-es.msi` y `-en.msi`), porque un `.msi` no puede cambiar de idioma al ejecutarse. Es **el mismo producto**: los dos comparten `UpgradeCode` y, dentro de una versión, el mismo `ProductCode`. Instalar el `.msi` del otro idioma de la misma versión no instala una segunda copia (Windows Installer lo rechaza); una versión más nueva, en cualquiera de los dos idiomas, actualiza a la anterior; una más vieja se niega con un mensaje.
- **Condiciones** (se miran antes de tocar nada; nunca bloquean desinstalar ni reparar):
  - Windows 11 22H2 o posterior (compilación 22621);
  - .NET Framework 4.8.1;
  - Smart App Control: **activado = no se instala** (Windows bloquearía FABX, que no está firmado) y el mensaje lo explica; **en evaluación = aviso** con Aceptar o Cancelar, y sigue. El instalador nunca pide apagarlo.
- **El servicio** `FABX`: `LocalSystem`, inicio automático, depende de `CryptSvc` y `mpssvc`. Si se cae, o se para con un error al arrancar, se reinicia a los 5 s, a los 30 s y después cada 60 s; el contador vuelve a cero tras un día.
- **La bandeja** arranca al iniciar sesión con un acceso directo en la carpeta Inicio común (nunca claves `Run`), y hay otro en el menú Inicio. Al final de la instalación, la casilla **"Abrir FABX ahora"** (marcada) la abre.
- **Actualizar** (instalar una versión más nueva encima): la versión vieja se quita dentro de la misma transacción que instala la nueva. Se conservan el estado, las aprobaciones, los cebos y el historial. Si la actualización falla o el usuario cancela, queda la versión vieja como estaba. La bandeja y el ayudante se cierran sin pedir reiniciar.

**Mantenerse**
- Al arrancar, el servicio activa **Redirection Guard** de Windows: como SYSTEM no sigue los junctions que haya creado un usuario normal en sus carpetas (los de Windows sí). Así nadie le hace leer, calcular el hash o retener con oplock un archivo al que el usuario no llega. (Hecho tras la revisión del Plan 3.)
- **Autocomprobación** al arrancar y cada pocos minutos: si un cebo ha desaparecido o una sesión ETW se ha parado (actualización de Windows, limpieza, otro programa), se vuelve a poner y se anota. Hecha en el Plan 3, cada `selfCheckMinutes` (5 por defecto):
  - retira los cebos de las aplicaciones reales que aparecieron;
  - planta los que faltan;
  - recoge archivos vigilados nuevos (un perfil nuevo de Chrome);
  - rearma los oplocks y reinicia el vigilante cuya sesión ETW se paró. Desde la 0.7.1 no espera a la siguiente: si una sesión termina sola, el vigilante avisa (`Stopped`) y la autocomprobación corre un segundo después; si termina una y otra vez, una vez por minuto;
  - mira cuántos avisos de archivos abiertos ha descartado Windows (`EventsLost`) y anota los que no había dicho, una línea por hora como mucho (0.7.1). Solo se anota: lo normal es un PC muy cargado, y no se puede saber de qué archivos eran;
  - quita las reglas del firewall de programas que ya no existen.
**Desinstalar** (desde "Aplicaciones instaladas" o con `msiexec /x`)
- **La pregunta:** si hay programas congelados, el desinstalador los nombra y pregunta si cerrarlos. **Sí** los cierra (recomendado). **No** los deja seguir, ya sin la protección de FABX. Si hay archivos en la cuarentena, la misma ventana avisa de que se borrarán. Es un cuadro de mensaje del propio MSI, no un diálogo nuestro: "Aplicaciones instaladas" desinstala con la interfaz básica, donde los diálogos propios no salen. Sin ventana (instalación silenciosa), o con `FABX_PENDING=close` o `FABX_PENDING=resume` en la línea de órdenes, no pregunta: cierra (o reanuda, según el valor). Nunca queda nada congelado.
- **Qué quita:**
  - la bandeja y el ayudante de todas las sesiones;
  - los cebos que FABX creó y siguen intactos (según el inventario con hashes);
  - el grupo `FABX` del firewall, las sesiones ETW `FABX*` y el servicio;
  - los accesos directos y los archivos de `Program Files\FABX`;
  - `%ProgramData%\FABX` (estado, historial y cuarentena).
- **Si algo no se pudo quitar**, lo dice. La limpieza imprime una línea (`Carpeta de estado: borrada`, `conservada` o `conservada (estado dañado)`) y el aviso se elige de ella; el desinstalador nunca falla por esto:
  - **conservada:** `%ProgramData%\FABX` se queda (su inventario es lo único que sabe qué cebos y qué pendientes quedan): al volver a instalar y desinstalar, la limpieza termina;
  - **conservada (estado dañado):** el estado no se puede leer, o hay una copia `state.corrupt-*.json` (aunque `state.json` sea válido: la copia puede tener un inventario viejo con cebos aún en disco). La carpeta se queda, el aviso dice que los cebos de una instalación anterior pueden seguir en su sitio y manda a los pasos a mano del README (volver a instalar no lo arregla);
  - **borrada, pero algo quedó** (o sin esa línea): el aviso remite a la lista de lo que queda y a los pasos a mano del README.
- **Lo que queda por diseño:**
  - un valor en `HKCU\Software\FABX` del usuario que instaló, si desinstala otro administrador (un número, inofensivo; los accesos directos sí se quitan);
  - si la desinstalación falla más tarde y Windows la deshace, el servicio vuelve pero los cebos y el estado ya no están: FABX los crea otra vez y vuelve a aprender.
- Una actualización nunca ejecuta la limpieza.
- Si Smart App Control se activa después de instalar y bloquea el código del propio desinstalador, hay pasos a mano en el README.

### 5.8 Versiones nuevas (0.6.0)

Lo pidió el usuario: que a quien tenga FABX le salga un aviso cuando haya una versión nueva, con un botón que la instale desde la propia aplicación.

- **Quién se conecta:** solo la bandeja (`UpdateSource`), que no tiene privilegios. Ni el servicio (SYSTEM) ni el ayudante elevado tienen código de red.
- **Cuándo:** dos minutos después de arrancar y luego una vez al día; si no hay respuesta, a la hora. Solo mientras el servicio está en marcha y dice que el usuario quiere saberlo.
- **Qué pregunta:** un `HEAD` a `https://github.com/Oscar1016/FABX-antivirus/releases/latest`. GitHub contesta con la dirección de la última versión publicada (`…/releases/tag/v0.6.0`) y FABX lee el número de ahí; no descarga ninguna página. No envía la versión instalada, el idioma ni nada del PC: GitHub ve la dirección IP y la palabra `FABX`, como cuando se abre su web.
- **Qué enseña:** un aviso (uno por versión, y otro a la semana si sigue sin instalarse), una franja en la ventana principal y una línea en el menú, los tres con "Actualizar". Lo que llega de la red solo se usa como tres números: nunca se enseña un texto suyo.
- **"Actualizar":**
  1. Descarga `SHA256SUMS.txt` y su firma, `SHA256SUMS.txt.sig`, de la misma página de la que los descargaría una persona. Cada redirección se comprueba antes de seguirla: solo `https` y solo `github.com` o `*.githubusercontent.com`.
  2. **Comprueba la firma** (0.7.0) con la clave pública que lleva dentro (`ReleaseSignature`). Sin ella, o si no es buena, no descarga nada más y lo dice.
  3. Descarga el `.msi` del idioma de la ventana. Abre el archivo de forma que nadie pueda cambiarlo, moverlo ni borrarlo, y solo entonces calcula su SHA-256. Si no es el publicado, lo borra y lo dice.
  4. Se lo da a Windows Installer (`/qb`, con `FABX_OPEN=1`). Es **Windows** quien pide permiso (UAC): sin él no se instala nada, y un malware sin permisos no gana nada pulsando el botón.
  5. El instalador cierra la bandeja, cambia los archivos y abre la nueva, sin privilegios. Si falla o se cancela a medias, vuelve la versión de antes y también se abre.
- **Se apaga** en "Ajustes" ("Avisar cuando haya una versión nueva"; en la 0.6.0, en el menú del icono). La opción es de todo el PC, la guarda el servicio (`updateNoticesOff`) y queda en el historial. Apagada, FABX no se conecta nunca.
- **La firma de las versiones** (0.7.0). El instalador y su huella salen del mismo sitio, así que quien robara la cuenta de GitHub podía publicar los dos y FABX los daba por buenos. Ahora la lista de huellas va firmada (ECDSA P-256) con una clave que nunca ha estado en GitHub:
  - la crea una sola vez `tools\release\New-SigningKey.ps1` en el PC de quien publica. Una copia se queda en el almacén de claves de Windows, no se puede sacar de ahí y pide su contraseña en cada firma; otra, de seguridad, se guarda en un USB;
  - `tools\release\Sign-Release.ps1` firma una versión ya compilada: antes comprueba que cada archivo es el de la lista y que lo compiló el workflow de este repositorio, en esa etiqueta. Se firma **antes de publicar**: una versión sin firma no la instala ningún FABX desde la 0.7.0;
  - una lista antigua, bien firmada en su día, no vale para una versión nueva: no nombra sus archivos;
  - para cambiar de clave, una versión firmada con la vieja lleva las dos. Si se pierden la clave y su copia, hay que publicar una versión para instalar a mano.
- **Riesgo que queda:** quien descarga a mano solo tiene la huella, la atestación de GitHub y SmartScreen. Y la firma dice que quien publica dio el visto bueno, no que el código esté libre de fallos. La cuenta de GitHub debe tener verificación en dos pasos, mejor con llave física o *passkey*.
- **Otro riesgo:** un programa sin firma que descarga y ejecuta un instalador se parece a lo que hace un malware, y algún antivirus podría marcarlo. Se descarga solo cuando el usuario lo pide, sin intérpretes ni archivos ocultos, para que se parezca lo menos posible.
- **Quien tenga la 0.5.1 o una anterior no recibe el aviso** (no lleva este código): tiene que instalar la 0.6.0 a mano, una vez.

## 6. Pruebas

- **Pruebas tempranas de viabilidad: hechas** (Plan 1). Resultados y conclusiones en `docs/viabilidad.md`; este diseño ya está actualizado con ellas. Pendiente: mirar una vez el selector de perfiles de Chrome/Edge con el perfil falso, durante el periodo de aprendizaje.
- Pruebas unitarias de la lógica de decisión (rutas, firmas, dueños, permitidos, qué se congela y qué no).
- **El FABX de las pruebas no toca los programas del usuario** (añadido tras la ronda elevada del Plan 3, en la que un test colgado dejó un FABX en consola toda la noche y congeló un programa del usuario): el modo consola admite uno solo a la vez y nunca con el servicio en marcha; las pruebas le pasan su propio grupo del firewall y `--only-descendants-of`, para que solo actúe sobre los programas que lanzan; y cada test colgado se corta a los 5 minutos.
- **CI en GitHub Actions** (`windows-2025`; los runners son Windows Server, no Windows 11, pero con compilación 22621 o posterior). Es una máquina de administrador y desechable, así que ahí se ejecutan:
  - la compilación y las pruebas sin administrador de Core, Service, Ui e Installer;
  - las pruebas de administrador (`RequiresAdmin`) de Core, Service y Ui, una detrás de otra;
  - el ciclo real de instalar, actualizar (a la versión siguiente) y desinstalar el `.msi`, solo con `FABX_DISPOSABLE_MACHINE=1`, que solo existe allí: nunca en el PC del usuario;
  - una medición en reposo tras instalar. Primeras cifras medidas: tres minutos en reposo en el runner de GitHub (2 núcleos): el servicio usó 0,41 s, 0,95 s y 0,42 s de CPU mientras arrancaban 15, 47 y 10 programas (FABX revisa cada programa que arranca; el minuto central fue el 0,35 % de esa máquina), y memoria 35 MB del servicio + 25 MB de la bandeja = 61 MB (objetivo: < 1 % y < 100 MB). El coste depende de la actividad del PC (cada programa que arranca se identifica, y cada apertura de archivo llega por ETW): con solo 4 programas por minuto se midieron 0,47–0,66 s por minuto. En un PC de 8 núcleos es de alrededor del 0,1 %;
  - el empaquetado: los dos `.msi`, el zip del ladrón falso y `SHA256SUMS.txt`.

  El comportamiento en Windows 11 de verdad se valida a mano en el PC del usuario (y en una máquina virtual con Windows 11 si hay).
- Prueba en el PC del usuario con Chrome, Discord y Roblox durante el periodo de aprendizaje.
- Antes de cada versión: comprobar VirusTotal (subir el binario lo hace público: se pide permiso al usuario).
- **Nunca** se usa malware real.

## 7. Que los antivirus no lo marquen

- Sin ofuscar, sin empaquetadores (UPX, etc.), sin descargar ni ejecutar código, sin inyectar en otros procesos, sin lanzar PowerShell, sin claves `Run`, sin tocar Defender.
- Metadatos completos (nombre, descripción, versión, copyright) en ejecutables y MSI.
- Listas de rutas en JSON, no en el ejecutable (§5.2). Lo mismo con las palabras que se buscan en un programa congelado (`config\rasgos.json`): una prueba comprueba que los programas de FABX no llevan ninguna.
- El programa nunca lee el contenido de los archivos reales del usuario: solo observa quién los abre (ETW).
- Compilación determinista en GitHub Actions desde el código público, hashes SHA-256 publicados y atestación de origen de GitHub.
- Si Defender marca una versión: enviarla a Microsoft como falso positivo y avisarlo en las notas de versión.
- Expectativa honesta: algún motor minoritario de VirusTotal puede marcarlo mientras no esté firmado.

## 8. Repositorio y licencia

- Repositorio público en GitHub, licencia **MIT**.
- README en español e inglés: qué hace, qué no, que Defender sigue activo, cómo verificar el hash, cómo desinstalar.
- `CLAUDE.md` del proyecto con comandos de compilación y pruebas; skills `sonnet-programar` y `haiku-repetitivo` en `.claude/skills/`.

## 9. Lo que se deja a quien lo construya

- Lista concreta de rutas de cebos y de archivos reales vigilados, y sus dueños, respetando la regla de oro.
- Mecanismo exacto de ETW y de suscripción al registro de seguridad, guiado por las pruebas de viabilidad.
- Formatos del JSON de configuración, del historial y del inventario.
- Diseño visual de bandeja y ventanas (sobrio, estilo Windows 11).
- Si el oplock sobre archivos reales (§5.3) entra en la primera versión.
- Duración del periodo de aprendizaje (orientativo: 3 días).
- Arm64.

## 10. Decisiones tomadas por Claude (el usuario puede cambiarlas)

- (Nombre FABX elegido por el usuario.)
- C# + .NET Framework 4.8.1, Windows 11 22H2+; instalador MSI con WiX.
- (Hasta la 0.5.1) Ninguna conexión a internet desde el programa; sin actualizaciones automáticas. **Cambiado por el usuario en la 0.6.0:** un aviso de versión nueva con un botón que la descarga y la instala (§5.8).
- Congelar y preguntar; nunca reanudar solo.
- Las aprobaciones piden confirmación de Windows (UAC), para que un malware no pueda aprobarse.
- Periodo de aprendizaje: capas 1 y 2 solo avisan unos días; la capa 3 activa desde el principio. (Retirado en la 0.3.0, §5.5.)
- Programas sin firmar en `Program Files` no van a cuarentena. (Desde la 0.3.0 no hay cuarentena por precaución en ningún sitio, §5.4.)
- (0.3.0) **Solo se actúa ante un robo:** se congela, desde el primer día, a un programa sin firma válida o a un intérprete que toca un cebo, un archivo vigilado o maneja un navegador; un programa firmado solo avisa. Instalar y ejecutar programas no tiene consecuencias (§5.4).
- Cebos de escritorio ocultos y de sistema (0.1.1: en la 0.1.0 solo ocultos, y se veían en el escritorio de quien muestra los archivos ocultos; al actualizar, el cebo que ya estaba se vuelve de sistema); perfil falso dentro de navegadores reales solo si se demuestra inofensivo.
- Español e inglés. Licencia MIT.
- (Plan 3) Firmantes de los dueños nuevos solo si se confirman en el propio PC, en la documentación del fabricante o en informes públicos de firma. Si no se confirman, no entran: Discord PTB/Canary y Atomic Wallet quedan fuera de la capa 2 por ahora.
- (Plan 3) El ladrón falso (`FABX.FakeStealer.exe`) se distribuye para comprobar la instalación. Solo intenta conectar con `192.0.2.1` (no lleva a ningún sitio), lee su propio archivo de prueba y abre un cebo sin leerlo.
- (Plan 5) WiX Toolset **5.0.2** y no 6 ni 7: su licencia añade una cuota de mantenimiento; la 5 es MS-RL y gratuita.
- (Plan 5) **Dos `.msi`, uno por idioma**, del mismo producto.
- (Plan 5) La pregunta al desinstalar es un **cuadro de mensaje del MSI**, porque "Aplicaciones instaladas" desinstala con la interfaz básica y ahí no salen los diálogos propios.
- (Plan 5) El ladrón falso se publica como **zip**, no como un `.exe` suelto y no dentro del `.msi` (un binario con nombre de ladrón en el instalador aumenta el riesgo de que los antivirus lo marquen, y desde `Program Files` no enseña la capa de red): necesita sus bibliotecas, y solo enseña la capa de red si se ejecuta desde una carpeta del usuario (desde `Program Files` no entra en cuarentena).
- (Plan 5) El riesgo de `COR_PROFILER` se queda documentado para la 0.1.0 (§5.1).
