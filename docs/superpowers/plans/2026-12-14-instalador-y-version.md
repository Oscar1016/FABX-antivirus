# FABX — Plan 5: Instalador y primera versión

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Que FABX se instale con doble clic y se quite del todo. El instalador `.msi`:
- deja el servicio en marcha, con reinicio automático;
- hace que la bandeja arranque al iniciar sesión;
- comprueba Windows 11 22H2+ y Smart App Control.

Al desinstalar, el `.msi` retira los cebos, las reglas del firewall, las sesiones y el servicio, sin dejar nada congelado. GitHub compila, prueba y publica la primera versión con sus hashes.

**Architecture:**
- `installer/FABX.Installer.wixproj`: un proyecto WiX (SDK de MSBuild `WixToolset.Sdk`). Instala por máquina en `C:\Program Files\FABX`.
- `FABX.Service.exe` gana dos órdenes para el desinstalador:
  - `--prepare-uninstall`: dice si hay programas congelados.
  - `--uninstall-cleanup`: retira los cebos, quita las reglas del grupo `FABX`, para las sesiones ETW y borra el estado.
- La bandeja se cierra cuando se lo pide el Gestor de reinicio (Restart Manager), así el desinstalador no pide reiniciar.
- `.github/workflows/build.yml` compila, prueba y genera el `.msi` y los hashes. Si hay etiqueta, publica.

**Tech Stack:**
- Lo de los Planes 1–4.
- WiX Toolset 5 (licencia MS-RL, código abierto), con las extensiones `WixToolset.Util.wixext` y `WixToolset.UI.wixext`.
- GitHub Actions en `windows-latest`.

**Spec:** `docs/diseno.md` §5.7 (instalar, mantenerse y desinstalar), §6 (CI), §7 (que los antivirus no lo marquen) y §8. Plan anterior: `docs/superpowers/plans/2026-12-08-bandeja-y-aprobaciones.md` ("Fuera de este plan").

## Antes de empezar (necesita al usuario)

- **Permiso para descargar WiX:** los paquetes `WixToolset.Sdk`, `WixToolset.Util.wixext` y `WixToolset.UI.wixext`, versión 5.x, desde NuGet al compilar. Es la única descarga nueva.
- **Decisión del usuario: cómo cerrar el riesgo de COR_PROFILER** (diseno.md §5.1, riesgos aceptados). La recomendación está en la Task 6. Si el usuario no elige, se hace la recomendada.

## Global Constraints

- Siguen vigentes las de los Planes 1–4:
  - el producto no hace ninguna conexión de red;
  - sin ofuscar, inyectar, PowerShell, claves `Run` ni tocar Defender;
  - nunca datos reales del usuario en los tests;
  - código en inglés y documentación en español;
  - tests de administrador con `Category=RequiresAdmin` y en serie.
- **Instalación por máquina:**
  - Carpeta `[ProgramFiles64Folder]FABX`, que hereda los permisos de Program Files (solo administradores escriben). FolderAccess la tiene que dar por buena: lo comprueba un test.
  - La bandeja arranca con un acceso directo en la carpeta Inicio común (`StartupFolder` en una instalación por máquina). Nunca claves `Run`.
- **Servicio:**
  - Nombre `FABX`, LocalSystem, inicio automático.
  - Dependencias: `CryptSvc` y `mpssvc`.
  - Recuperación: reiniciar a los 5 s, a los 30 s y luego cada 60 s; el contador se pone a cero tras 1 día.
- **Condiciones de instalación:**
  - **Windows:** compilación 22621 o posterior (`CurrentBuildNumber`). Si no, mensaje y no se instala.
  - **.NET Framework:** 4.8.1 (`Release` ≥ 533320).
  - **Smart App Control** (`HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy\VerifiedAndReputablePolicyState`):
    - Con 1 (activado), el instalador explica que Windows bloqueará FABX y no se instala.
    - Con 2 (evaluación), avisa y deja seguir.
    - Nunca pide apagarlo.
- **Desinstalar deja Windows como estaba:**
  - Cebos: solo se quitan los que FABX creó y siguen intactos.
  - Se quitan las reglas del grupo `FABX`, las sesiones ETW `FABX*`, el servicio, la bandeja y la carpeta de estado.
  - Programas congelados pendientes: se pregunta al usuario si cerrarlos o dejarlos seguir. Nunca se quedan congelados.
  - La carpeta de cuarentena de archivos se borra con todo lo que contiene, tras avisar en la misma pregunta.
- **Versión y metadatos:**
  - `Version` en `Directory.Build.props` (0.1.0 para la primera versión) es la versión de los ejecutables y del `.msi`.
  - Metadatos completos (Company, Product, Description, Copyright) en todos los ejecutables y en el `.msi`.
  - Icono `fabx.ico` en los ejecutables y en "Aplicaciones instaladas".
- **CI:**
  - `ContinuousIntegrationBuild=true`, SDK fijado por `global.json`.
  - Pruebas sin administrador siempre. Las de administrador, en el runner, uno detrás de otro (los runners de GitHub son administradores y desechables).
  - Hashes SHA-256 publicados.
  - Atestación de origen (`actions/attest-build-provenance`) solo cuando el repositorio sea público.

## Review Focus

1. **Desinstalar con programas congelados o con la bandeja abierta.**
   - No queda nada congelado.
   - No pide reiniciar.
   - No quedan reglas, sesiones ni servicio.
   - Test en Task 4 (prueba en máquina desechable del CI).
2. **Actualizar** (instalar 0.1.1 encima de 0.1.0).
   - El estado (aprobaciones, inventario de cebos, historial) se conserva.
   - El servicio se para y vuelve a arrancar.
   - No se borra nada del usuario.
   - Test en Task 4.
3. **Smart App Control encendido, o Windows antiguo:** mensaje claro, no se instala y nada queda a medias. Test en Task 3.
4. **La carpeta de instalación es la de confianza de la bandeja:** tras instalar, la bandeja se conecta y el ayudante obtiene nivel Elevated. Test en Task 4.
5. **El `.msi` y los ejecutables no parecen malware:** metadatos completos, sin empaquetar. Antes de publicar se comprueba VirusTotal, con permiso del usuario (subir el archivo lo hace público). Paso en Task 7.

---

### Task 1: Icono y metadatos de los ejecutables

**Files:**
- Create: `src/FABX.Ui/fabx.ico` (generado por un test de FABX.Ui.Tests desde `TrayIcons`: 16, 20, 24, 32, 48 y 256 px; el test solo escribe si `FABX_WRITE_ICON` apunta al archivo)
- Modify: `Directory.Build.props`, los `.csproj` de Tray, Approve, Service y FakeStealer (`ApplicationIcon`, `AssemblyTitle`)

- [ ] **Step 1: Test que falla:** `ExecutablesHaveMetadataAndIcon`, por reflexión sobre los ensamblados compilados. Cada exe tiene Company, Product, Description, Copyright, FileVersion = `Version`, y su icono incrustado no es el de Windows por defecto.
- [ ] **Step 2: Generar** `fabx.ico` con el test y comprobar que es un ICO válido de 6 tamaños.
- [ ] **Step 3: Implementar.** Ejecutar las suites sin administrador. Expected: pasan.
- [ ] **Step 4: Commit** `feat: FABX icon and full metadata on every executable`.

### Task 2: Órdenes del servicio para instalar y desinstalar

**Files:**
- Modify: `src/FABX.Service/Program.cs`
- Create: `src/FABX.Service/Uninstall.cs`
- Test: `tests/FABX.Service.Tests/UninstallTests.cs`

**Interfaces:**
- `FABX.Service.exe --pending` escribe en la salida, en JSON, la lista de programas congelados pendientes (nombre y ruta). Código 0. Lo usa el diálogo del desinstalador.
- `FABX.Service.exe --uninstall-cleanup [--resume|--close] [--state <carpeta>]`:
  - Se niega (código 2) si el servicio está en marcha.
  - Con `--resume` reanuda (ResumeFully) los pendientes que siguen siendo el mismo proceso; con `--close` los cierra.
  - Retira todos los cebos intactos (`DecoyPlanter.RetireAll`).
  - Quita las reglas del grupo `FABX` (`RemoveAll`) y para las sesiones ETW de FABX.
  - Borra la carpeta de estado, cuarentena incluida.
  - Escribe un resumen.
  - Códigos: 0 hecho, 1 algo se dejó (lo dice), 2 servicio en marcha.

- [ ] **Step 1: Tests que fallan** (sin administrador donde se pueda, con carpeta de estado temporal y un motor sin arrancar):
  - `Pending_lists_frozen_programs_as_json`.
  - `Cleanup_refuses_while_the_service_runs`.
  - `Cleanup_resume_thaws_the_same_process_only`: un TestHelper congelado de verdad se reanuda; un pendiente con el PID reutilizado no se toca.
  - `Cleanup_leaves_files_that_are_not_FABX_s` (un cebo cambiado se deja y se dice).
  - Con RequiresAdmin: `Cleanup_removes_the_firewall_group_and_etw_sessions`, con grupo de prueba.
- [ ] **Step 2-4: Implementar**, pasar las suites y hacer commit: `feat(service): pending list and uninstall cleanup commands`.

### Task 3: El instalador (WiX)

**Files:**
- Create: `installer/FABX.Installer.wixproj`, `installer/Package.wxs`, `installer/Files.wxs`, `installer/Conditions.wxs`, `installer/UninstallDialog.wxs`, `installer/License.rtf` (MIT, español e inglés)
- Modify: `FABX.sln`, `src/FABX.Tray/TrayApp.cs` (cerrar con el Gestor de reinicio: `WM_QUERYENDSESSION` con `ENDSESSION_CLOSEAPP`)

**Interfaces:**
- `Package`:
  - `Scope="perMachine"`, `UpgradeCode` fijo (GUID nuevo, anotado en el plan al crearlo): `A6813801-824B-43E0-AA84-120AF79FD50F`. No se cambia nunca.
  - `MajorUpgrade` con "ya hay una versión más nueva" en español e inglés.
  - `MediaTemplate EmbedCab="yes"`.
  - Icono en "Aplicaciones instaladas" (`ARPPRODUCTICON`), y además `ARPHELPLINK` y `ARPURLINFOABOUT` con la URL del repositorio.
- Componentes:
  - todos los ejecutables y DLL de Service, Tray, Approve y FakeStealer, sin duplicados;
  - `config\fabx.json`;
  - `License.rtf`.
- `ServiceInstall`:
  - `FABX`, LocalSystem, automático, `Vital="yes"`.
  - `ServiceDependency` `CryptSvc` y `mpssvc`.
  - `util:ServiceConfig`: reinicio a los 5 s, 30 s y 60 s, contador a cero en 1 día.
- `ServiceControl`: arranca al instalar y para y quita al desinstalar.
- Acceso directo `FABX` en `StartupFolder` hacia `FABX.Tray.exe`, y otro en el menú Inicio.
- Condiciones (Global Constraints) y textos en español e inglés según el idioma del sistema (`Localization` es-ES y en-US).
- Interfaz: `WixUI_Minimal` con la licencia.
- Al desinstalar:
  - Una acción inmediata llama a `--pending`.
  - Si hay congelados, un diálogo lo pregunta: "Hay N programas congelados. ¿Cerrarlos o dejarlos seguir?". Por defecto, cerrarlos.
  - Una acción diferida, sin suplantar al usuario (`Impersonate="no"`), llama a `--uninstall-cleanup` con la elección, después de parar el servicio y antes de quitar los archivos.
  - Las acciones de desinstalación no hacen fallar la instalación: un error se apunta en el registro del MSI.
- La bandeja en marcha se cierra con `util:CloseApplication` y el Gestor de reinicio, sin pedir reinicio.

- [ ] **Step 1: Compilar el `.msi`** con `dotnet build installer -c Release`. Expected: `FABX-0.1.0-x64.msi`, sin advertencias de ICE (`-sice` prohibido).
- [ ] **Step 2: Tests sin instalar nada** (`tests/FABX.Installer.Tests`, nuevo):
  - leen el `.msi` con la API de MSI (`MsiOpenDatabase`, solo lectura);
  - comprueban la tabla `ServiceInstall` (nombre, cuenta, arranque, dependencias), `ServiceControl` (stop y remove al desinstalar), `Shortcut` (Startup) y que no hay entradas `Registry` en claves `Run`;
  - comprueban las condiciones de `LaunchCondition` y la secuencia de las acciones de desinstalación.
- [ ] **Step 3: Commit** `feat(installer): MSI with service, tray at sign-in and clean uninstall`.

### Task 4: Instalar, actualizar y desinstalar de verdad (máquina desechable)

**Files:**
- Create: `tests/FABX.Installer.Tests/InstallRoundTripTests.cs` (`Category=Installs`: nunca en el PC del usuario; solo en el runner de CI)

- [ ] **Step 1: Tests**, que se saltan si no hay `FABX_DISPOSABLE_MACHINE=1`:
  - `Install_starts_the_service_and_the_install_folder_is_trusted`: msiexec /i silencioso; el servicio está en marcha; `FolderAccess.OnlyAdminsCanWrite(Program Files\FABX)` es true; un cliente con la imagen de la bandeja instalada recibe nivel Tray.
  - `Upgrade_keeps_the_state`: instalar 0.1.0, aprobar algo, instalar 0.1.1 compilado en la misma ronda; la aprobación sigue y el servicio vuelve a estar en marcha.
  - `Uninstall_leaves_nothing`, con un TestHelper congelado pendiente y `--close` por la propiedad del MSI:
    - el proceso termina;
    - no quedan servicio, reglas `FABX`, sesiones `FABX*`, carpeta de estado, archivos ni accesos directos;
    - los cebos creados se han retirado.
- [ ] **Step 2:** Se ejecutan en CI (Task 5). En el PC del usuario no se ejecutan.
- [ ] **Step 3: Commit** `test(installer): install, upgrade and uninstall round trip on a disposable machine`.

### Task 5: Compilación y pruebas en GitHub Actions

**Files:**
- Create: `.github/workflows/build.yml`

**Interfaces:**
- Disparadores: `push` y `pull_request` a `main` y `feat/**`; etiquetas `v*`.
- Pasos, en `windows-latest`:
  1. checkout;
  2. `actions/setup-dotnet` con `global.json`;
  3. `dotnet build -c Release` con `CI=true`;
  4. pruebas sin administrador por proyecto, uno detrás de otro;
  5. pruebas de administrador por proyecto, uno detrás de otro, con `--blame-hang-timeout 5m`;
  6. pruebas de instalación con `FABX_DISPOSABLE_MACHINE=1`;
  7. `.msi`;
  8. `SHA256SUMS.txt`;
  9. artefacto.
- Con una etiqueta `v*`:
  - publica una Release en borrador con el `.msi`, `FABX.FakeStealer.exe` y `SHA256SUMS.txt`, y las notas de `docs/release-notes/<versión>.md`;
  - atestación solo si `github.event.repository.private == false`.
- Permisos mínimos (`contents: read`; `contents: write`, `id-token: write` y `attestations: write` solo en el trabajo de publicar).

- [ ] **Step 1:** Validar el YAML (`actionlint` si está disponible sin descargar nada nuevo; si no, revisión).
- [ ] **Step 2: Commit** `ci: build, test and package on GitHub Actions`.
- [ ] **Step 3:** Subir la rama (está autorizado subir a la rama de trabajo) y leer el resultado del primer run con `gh`. Arreglar lo que falle, con su test.

### Task 6: Cerrar el riesgo de COR_PROFILER en el ayudante

Recomendación, salvo que el usuario elija otra cosa: comprobar los módulos del ayudante en el servicio. Cuando un cliente con imagen `FABX.Approve.exe` pide nivel Elevated, el servicio:
- lee los módulos cargados del proceso cliente (`EnumProcessModulesEx`, `GetModuleFileNameEx`);
- rechaza la petición si alguno está fuera de la carpeta de Windows (sin sus subcarpetas escribibles), de la del .NET Framework o de la carpeta de confianza de FABX;
- también rechaza si el bloque de entorno del cliente tiene `COR_ENABLE_PROFILING=1`.

Un perfilador inyectado por el entorno del usuario vive en una carpeta del usuario, así que se le ve.

**Files:**
- Modify: `src/FABX.Core/Ipc/PipePeers.cs`, `src/FABX.Core/Ipc/Authorization.cs`
- Test: `tests/FABX.Core.Tests/PipeTests.cs` (lógica pura de la lista de carpetas permitidas) y un test RequiresAdmin con un proceso elevado que carga una DLL de una carpeta temporal (la DLL es una copia de una del .NET Framework, no código nuevo).

- [ ] **Step 1-4:** tests, implementación y commit `feat(core): the elevated helper must load only Windows, .NET and FABX modules`. Después, el riesgo aceptado se reescribe en diseno.md §5.1 como cerrado o reducido.

### Task 7: Documentación, revisión, ronda de administrador y versión 0.1.0

**Files:**
- Modify: `docs/diseno.md` (§5.7 como quedó), `README.md` (cómo instalar, verificar el hash y desinstalar; en español e inglés; quitar "no lo instales" solo cuando la Release exista), `CLAUDE.md`
- Create: `docs/release-notes/0.1.0.md`

- [ ] **Step 1: Documentar.**
- [ ] **Step 2: Revisión final** de la rama (revisor fresco, el modelo más capaz) y arreglos con test en rojo y en verde.
- [ ] **Step 3: Ronda de administrador en el PC del usuario, con su permiso:** Core, Service y Ui, uno detrás de otro. Las pruebas de instalación no se ejecutan en su PC.
- [ ] **Step 4: VirusTotal, solo con permiso del usuario** (subir el archivo lo hace público). Se anotan los motores que lo marquen.
- [ ] **Step 5: Etiqueta `v0.1.0`**, solo con la palabra del usuario. La Release queda en borrador hasta que él la publique.
- [ ] **Step 6: Commit** `docs: plan 5 installer and first release`.

## Fuera de este plan

- Arm64.
- Restaurar un archivo de la cuarentena desde el historial.
- "Dejarlo seguir sin aprobar" para grupos cuyo culpable ya no existe.
- Firma de código (SignPath Foundation), cuando el proyecto sea público y tenga recorrido (§1).
- Motivos del motor con código, para traducirlos al inglés.

## Cierre del plan (decisiones de Claude y pendientes)

Hecho y probado: Tasks 1–7 y una 3b añadida. GitHub Actions (`windows-2025`) compila, pasa todas las pruebas (también las de administrador), instala, actualiza y desinstala FABX de verdad y mide el consumo en reposo; todo en verde (runs 6 y 7 del 2026-12-15). La ronda de administrador en el PC del usuario pasó el 2026-12-14.

Decisiones tomadas por Claude que el usuario puede cambiar:
- WiX 5.0.2 (no 6 ni 7, que añaden una cuota de mantenimiento a su licencia).
- Dos `.msi`, uno por idioma, del mismo producto (mismo `ProductCode` por versión).
- La pregunta al desinstalar es un cuadro de mensaje del MSI (Configuración desinstala con la interfaz básica); sin ventana, o con `FABX_PENDING`, no pregunta y cierra.
- Recuperación del servicio con una acción propia (WiX 5 escribe mal la tabla de fallos), también si falla al arrancar.
- Task 3b: FABX nunca congela al arrancar sus propios programas (`FABX.Approve.exe`, `FABX.Tray.exe`, `FABX.Service.exe`) de su carpeta protegida. Sin esto, el servicio instalado habría congelado al ayudante en cada aprobación.
- La carpeta de estado por defecto: lo que un usuario haya puesto en `C:\ProgramData\FABX` se aparta (renombrado) para que nadie impida instalar FABX.
- El ladrón falso sale del `.msi` y se publica solo como zip.
- Defender se reconoce con las dos firmas que usa su motor (`Microsoft Windows Publisher` y, desde la plataforma 4.18.26110, `Microsoft Windows`).
- El riesgo de `COR_PROFILER` queda documentado para la 0.1.0 (propuesta de Claude, sin objeción del usuario).
- La prueba de consumo mide tres minutos y limita el más tranquilo a un 1 % de un núcleo: el central dependía de lo que hacía el runner (con 11 programas arrancados en ese minuto llegó a 0,656 s).

Pendientes menores (aplazados):
- `--console --state` sin valor usa la carpeta por defecto; `Pending` no captura `SecurityException`.
- Las líneas de rechazo del ayudante por módulos no se agrupan (un bucle podría empujar historial antiguo).
- El aviso en inglés del desinstalador lista en español lo que quedó.
- Mejora posible: guardar la identidad de cada programa (clave: volumen, id de archivo y USN, que un usuario no puede falsificar) para no recalcular su huella y su firma en cada arranque (~15 ms por programa).

Falta, con la palabra del usuario: VirusTotal, una ronda a mano en un Windows 11 desechable (Windows Sandbox es una característica opcional de Windows), unir a `main`, la etiqueta `v0.1.0` y quitar el aviso "no lo instales" del README cuando exista la Release.

