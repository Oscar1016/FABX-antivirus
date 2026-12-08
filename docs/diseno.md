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
- Sin actualizaciones automáticas (justo el problema de confianza de ABA). Se actualiza a mano desde GitHub.

**Anti-objetivos (sería un fracaso aunque "funcione")**
- Que rompa o borre datos reales del usuario (perfiles de navegador, Discord, Roblox, carteras).
- Que congele Windows o programas legítimos a menudo (falsas alarmas constantes → el usuario lo desinstala).
- Que los antivirus lo marquen como malware.
- Que el propio programa abra un agujero (por ejemplo, que un malware sin permisos pueda usarlo para aprobarse a sí mismo).
- Que envíe datos del usuario a cualquier sitio. El programa **no hace ninguna conexión a internet**.

## 3. Restricciones

- Windows 11 **22H2 o posterior** (trae .NET Framework 4.8.1; 21H2 ya no tiene soporte de Microsoft). x64 primero; Arm64 después si no complica. Ediciones Home y Pro.
- Sin driver de núcleo (exigiría firma EV y aprobación de Microsoft). Consecuencia aceptada: no se puede interceptar nada *antes* de que ocurra con garantía; todo es "reaccionar en milisegundos", y por eso la capa 3 es la red de seguridad.
- Sin firma de código: SmartScreen avisará de "editor desconocido". Se compensa con código limpio (§7).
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
- **App de bandeja** (una por usuario con sesión, sin privilegios, arranca al iniciar sesión mediante el mecanismo estándar del instalador; nunca claves `Run` escritas por el servicio). Muestra avisos, ventanas de decisión e historial.
- **Comunicación** servicio ↔ bandeja por *named pipe* local con ACL restringida. El servicio comprueba que el cliente es nuestra app instalada (ruta en `Program Files` y hash igual al instalado).
- **Las aprobaciones se confirman con el aviso de Windows (UAC).** Un malware que corre como el usuario podría inyectarse en la bandeja o simular clics en "Es mío". Por eso las decisiones que *dejan pasar* algo ("Es mío", "Permitir internet", "Confío") las confirma un pequeño ayudante que se eleva con UAC: ese aviso sale en el escritorio seguro, donde ningún programa puede pulsar por el usuario. Las decisiones que *bloquean* ("Cerrar", "Mantener bloqueado") no piden nada. Las aprobaciones son poco frecuentes.
- **Instalador MSI** (WiX Toolset). Al desinstalar llama al servicio para deshacer todo (§5.7).
- **Programa de prueba "ladrón falso"** (inofensivo, en el repo y en las versiones): abre cebos y un archivo de prueba vigilado (creado por la propia prueba, nunca datos reales) e intenta conectar a `192.0.2.1`, una dirección reservada para documentación que no lleva a ningún sitio. Si el firewall lo bloquea, la conexión falla al instante con "acceso denegado", así se comprueba la capa 3 sin contactar con nadie. Es la única pieza que intenta una conexión.

Lenguaje: **C# sobre .NET Framework 4.8.1** (ya viene en Windows 11 22H2+: sin runtime que instalar, ejecutables pequeños, pocos falsos positivos). Se compila con el SDK moderno de .NET; las funciones de C# que .NET Framework no soporta se evitan o se cubren con paquetes oficiales. Compilación determinista con SDK fijado. Dependencias mínimas y solo oficiales de Microsoft (p. ej. `Microsoft.Diagnostics.Tracing.TraceEvent` para ETW).

### 5.2 Capa 1 — Cebos

- Archivos y carpetas falsos donde buscan los ladrones: navegadores que el usuario no tiene, carteras de cripto, Telegram, Steam, FileZilla, archivos tipo `contraseñas.txt` (ocultos en escritorio/documentos para no ensuciar), etc. Contenido con formato plausible, nunca datos válidos.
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

### 5.4 Capa 3 — Cuarentena de internet (la que impide el envío)

- El servicio ve cada proceso nuevo casi al instante (ETW de procesos) y decide:
  - **Firmado válidamente** → no se toca.
  - **Sin firmar (o firma inválida), ejecutado desde una carpeta escribible por el usuario** (cualquier ruta bajo `C:\Users`, `Temp`, unidades USB) **y no aprobado** → se congela un instante con todo su árbol de procesos, se crea una regla de Windows Firewall que **bloquea toda su salida a otras máquinas** (IPv4 e IPv6, todos los perfiles de red), y se reanuda. Corre normal, pero sin internet.
  - Los programas instalados en `Program Files` (solo escribible por administradores) no entran en cuarentena aunque no estén firmados.
- Aviso no bloqueante en la bandeja: *"‹programa› es nuevo y no está firmado. Lo he dejado sin internet."* Botones **Permitir internet** (con confirmación de Windows, §5.1), **Mantener bloqueado**, **Cerrar programa**.
- Las aprobaciones se guardan por **hash**: si el archivo cambia, se vuelve a bloquear y a preguntar. Para programas sin firmar que se actualizan solos, opción avanzada "Permitir siempre esta carpeta".
- Hay una ventana de milisegundos entre que el proceso nace y se congela (sin driver no se puede evitar). Se acepta: un ladrón necesita bastante más tiempo para reunir los datos antes de enviarlos. Para que sea de milisegundos y no de segundos, un programa nuevo de una carpeta escribible se congela en cuanto se ve, antes de calcular su hash y su firma (con un ejecutable inflado de 1 GB eso tarda segundos), y se reanuda si resulta firmado o aprobado. Uno que ya resultó bien no se vuelve a congelar mientras no cambie su tamaño ni su fecha de escritura; aun así, cada arranque se identifica y se decide.
- **Hijos de un programa en cuarentena** (`powershell`, `curl`, `cmd`, o ejecutables del sistema usados para camuflarse como `RegAsm`/`MSBuild`): se congelan y se pregunta, porque no se puede bloquear por ruta un programa de Windows sin afectar a todos.
- Una regla nueva no corta conexiones ya abiertas: el servicio las corta activamente cuando puede (IPv4). Como el proceso se congela al nacer, casi nunca habrá conexiones previas.
- Las reglas propias se limpian cuando el ejecutable ya no existe: si falta en dos autocomprobaciones seguidas y ningún proceso en cuarentena arrancado desde esa ruta sigue vivo (un programa puede renombrar o borrar su propio ejecutable para perder la regla).
- **Cómo quedó** (Plan 3):
  - Una regla de salida por ruta en el grupo `FABX`, que bloquea todos los protocolos en todos los perfiles. FABX solo lee, crea o borra reglas de su grupo, y nunca enciende ni apaga el firewall.
  - Congelar durante la regla: al nacer el árbol es solo él, así que se congela el programa, se crea la regla y se reanuda. Si ya estaba congelado (sin firmar y como administrador), sigue congelado.
  - Si el firewall está apagado en algún perfil activo, o una directiva de grupo ignora las reglas locales, la regla se crea igual y el aviso dice que ese programa sigue con internet; lo mismo si la regla no se pudo crear. Solo una regla que se aplica se describe como "sin internet". Si el firewall deja de aplicar las reglas más tarde, la autocomprobación lo avisa una vez, y también cuando vuelve.
- **Programa sin firmar que arranca con permisos de administrador:** se congela al nacer y aviso grande: *"Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?"* **Cerrarlo** / **Confío** (con confirmación de Windows; sigue sin internet salvo que también se permita). Si el usuario confía, ese riesgo es suyo y se le dice.

### 5.5 Periodo de aprendizaje

Los primeros días tras instalar, las capas 1 y 2 **solo avisan** (no congelan) para detectar falsas alarmas con los programas del usuario. La capa 3 funciona desde el primer día (solo afecta a programas nuevos sin firmar, y pregunta), así que durante el aprendizaje un ladrón seguiría sin poder enviar nada. Al acabar, el programa propone activar el congelado. Hasta que el usuario lo acepta (el estado guarda `freezingEnabled`; el Plan 4 lo pregunta en la bandeja), las capas 1 y 2 siguen solo avisando. La capa 3, incluida la congelación de programas sin firma que arrancan como administrador, no depende de esto.

### 5.6 Qué ve el usuario cuando salta una alarma

```
⚠ He congelado un programa sospechoso
  Hack Launcher.exe   (sin firmar)
  C:\Users\…\Downloads\Hack Launcher.exe
  Intentó abrir: contraseñas guardadas de Chrome (cebo)
  Hora: 18:42:07

  [ Cerrar y poner en cuarentena ]   [ Es mío, dejarlo seguir ]
                 Ver detalles
```

- **Cerrar y poner en cuarentena:** mata el proceso y su árbol, mueve el ejecutable a una carpeta de cuarentena protegida (solo admins, sin permiso de ejecución) y lo registra.
- **Es mío** (con confirmación de Windows): reanuda y lo permite para ese archivo — por editor + nombre si está firmado, por hash si no. Se puede deshacer desde el historial.
- **Reanudar o cerrar es para todo el grupo** (añadido tras las pruebas del Plan 2): el programa y los hijos que se congelaron con él, como su `conhost.exe` (todos están en los pendientes). Si solo se trata el programa, sus hijos se quedan congelados para siempre. Y se reanuda hasta que ningún hilo quede suspendido: si algo lo congeló dos veces, una sola reanudación lo deja congelado.
- Si nadie responde, **sigue congelado**. Si el servicio se reinicia, recupera los pendientes y vuelve a mostrar el aviso.
- Historial de los últimos 90 días; exportarlo es siempre decisión del usuario y oculta el nombre de usuario de las rutas.
- Idiomas: español e inglés (según Windows).

### 5.7 Instalar, mantenerse y desinstalar

- MSI estándar; pide administrador. Comprueba Windows 11 22H2+ y Smart App Control.
- Al arrancar, el servicio activa **Redirection Guard** de Windows: como SYSTEM no sigue los junctions que haya creado un usuario normal en sus carpetas (los de Windows sí). Así nadie le hace leer, calcular el hash o retener con oplock un archivo al que el usuario no llega. (Hecho tras la revisión del Plan 3.)
- **Autocomprobación** al arrancar y cada pocos minutos: si un cebo ha desaparecido o una sesión ETW se ha parado (actualización de Windows, limpieza, otro programa), se vuelve a poner y se anota. Hecha en el Plan 3, cada `selfCheckMinutes` (5 por defecto):
  - retira los cebos de las aplicaciones reales que aparecieron;
  - planta los que faltan;
  - recoge archivos vigilados nuevos (un perfil nuevo de Chrome);
  - rearma los oplocks y reinicia el vigilante cuya sesión ETW se paró;
  - quita las reglas del firewall de programas que ya no existen.
- **Desinstalar** (desde "Aplicaciones instaladas"): si hay procesos congelados pendientes, muestra la lista y pregunta. Quita solo los cebos que creó y siguen intactos (según su inventario con hashes); si en una carpeta de cebos hay archivos que no son suyos, los deja y lo dice. Quita sesiones ETW, reglas de firewall propias, servicio y bandeja. (Ya no hay directiva de auditoría que restaurar.)

## 6. Pruebas

- **Pruebas tempranas de viabilidad: hechas** (Plan 1). Resultados y conclusiones en `docs/viabilidad.md`; este diseño ya está actualizado con ellas. Pendiente: mirar una vez el selector de perfiles de Chrome/Edge con el perfil falso, durante el periodo de aprendizaje.
- Pruebas unitarias de la lógica de decisión (rutas, firmas, dueños, permitidos, qué se congela y qué no).
- **El FABX de las pruebas no toca los programas del usuario** (añadido tras la ronda elevada del Plan 3, en la que un test colgado dejó un FABX en consola toda la noche y congeló un programa del usuario): el modo consola admite uno solo a la vez y nunca con el servicio en marcha; las pruebas le pasan su propio grupo del firewall y `--only-descendants-of`, para que solo actúe sobre los programas que lanzan; y cada test colgado se corta a los 5 minutos.
- CI en GitHub Actions: los runners son Windows Server, no Windows 11. Cubren compilación, pruebas unitarias, instalar/desinstalar y el ladrón falso. El comportamiento en Windows 11 se valida a mano en el PC del usuario (y en una máquina virtual con Windows 11 si hay).
- Prueba en el PC del usuario con Chrome, Discord y Roblox durante el periodo de aprendizaje.
- Antes de cada versión: comprobar VirusTotal (subir el binario lo hace público: se pide permiso al usuario).
- **Nunca** se usa malware real.

## 7. Que los antivirus no lo marquen

- Sin ofuscar, sin empaquetadores (UPX, etc.), sin descargar ni ejecutar código, sin inyectar en otros procesos, sin lanzar PowerShell, sin claves `Run`, sin tocar Defender.
- Metadatos completos (nombre, descripción, versión, copyright) en ejecutables y MSI.
- Listas de rutas en JSON, no en el ejecutable (§5.2).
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
- Ninguna conexión a internet desde el programa; sin actualizaciones automáticas.
- Congelar y preguntar; nunca reanudar solo.
- Las aprobaciones piden confirmación de Windows (UAC), para que un malware no pueda aprobarse.
- Periodo de aprendizaje: capas 1 y 2 solo avisan unos días; la capa 3 activa desde el principio.
- Programas sin firmar en `Program Files` no van a cuarentena.
- Cebos de escritorio ocultos; perfil falso dentro de navegadores reales solo si se demuestra inofensivo.
- Español e inglés. Licencia MIT.
- (Plan 3) Firmantes de los dueños nuevos solo si se confirman en el propio PC, en la documentación del fabricante o en informes públicos de firma. Si no se confirman, no entran: Discord PTB/Canary y Atomic Wallet quedan fuera de la capa 2 por ahora.
- (Plan 3) El ladrón falso (`FABX.FakeStealer.exe`) se distribuye para comprobar la instalación. Solo intenta conectar con `192.0.2.1` (no lleva a ningún sitio), lee su propio archivo de prueba y abre un cebo sin leerlo.
