# FABX — Plan 4: Bandeja, avisos y aprobaciones

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Que el usuario vea y decida. Cuando FABX congela un programa o lo deja sin internet, la bandeja lo avisa al momento y ofrece los botones del diseño. Lo que bloquea se hace con un clic. Lo que deja pasar ("Es mío", "Permitir internet", "Confío") pide el aviso de Windows (UAC) y una confirmación que ningún programa puede pulsar. Hay historial, aprobaciones que se pueden quitar, propuesta de activar el congelado al acabar el aprendizaje, y textos en español e inglés.

**Architecture:**
- `FABX.Core`:
  - El motor gana grupos de congelados con sus detalles, avisos de programas sin internet y las decisiones sobre ellos.
  - Una foto del estado con número de versión y espera hasta el siguiente cambio.
  - `Quarantine/`: mover un ejecutable a la cuarentena de archivos.
  - `Ipc/`: canal con nombre (`\\.\pipe\FABX`) con ACL estricta, verificación del otro extremo y permisos por nivel.
- `FABX.Service` sirve el canal desde el motor.
- `FABX.Ui` (biblioteca WinForms): textos es/en, tema claro/oscuro, ventanas y la lógica de qué mostrar.
- `FABX.Tray.exe`: icono, sin privilegios, uno por sesión.
- `FABX.Approve.exe`: ayudante con `requireAdministrator` que confirma y envía las aprobaciones.

**Tech Stack:**
- El de los Planes 1–3.
- WinForms y System.Drawing de .NET Framework 4.8.1.
- Canales con nombre: `CreateNamedPipe` por P/Invoke envuelto en `NamedPipeServerStream`.
- `DataContractJsonSerializer`.
- `DwmSetWindowAttribute` para las esquinas redondeadas de Windows 11.
- Ningún paquete nuevo.

**Spec:** `docs/diseno.md` (§5.1, §5.4–5.7, §7). Plan anterior: `docs/superpowers/plans/2026-12-07-capas-de-proteccion.md` (su "Fuera de este plan" define este).

## Global Constraints

- Siguen vigentes las de los Planes 1–3:
  - net481 x64, C# moderno con los polyfills de `src/FABX.Core/Polyfills.cs`;
  - el producto no hace ninguna conexión de red;
  - sin ofuscar, inyectar, lanzar PowerShell, claves `Run` ni tocar Defender;
  - nunca datos reales del usuario en los tests;
  - código e identificadores en inglés, documentación en español;
  - tests de administrador con `Category=RequiresAdmin`;
  - `FABX.Service.Tests` en serie, y el FABX de los tests con `--only-descendants-of` y su grupo `FABX-Test-<guid>`.
- **Lo que deja pasar algo necesita nivel `Elevated`:**
  - "Es mío", "Confío", "Permitir internet" y "Permitir siempre esta carpeta".
  - Lo pide solo `FABX.Approve.exe` en la carpeta de confianza, con su token elevado comprobado en la propia conexión.
  - Lo que bloquea o reduce permisos va con nivel `Tray`: cerrar, mantener bloqueado, quitar una aprobación y activar el congelado.
- **Nunca actuar sobre otro proceso:**
  - Reanudar, cerrar o matar solo se hace si el PID sigue siendo el mismo proceso: misma hora de arranque, ±1 s.
  - Si no, el miembro se da por terminado y se quita.
- **Nunca mover un archivo de Windows ni seguir enlaces:**
  - La cuarentena de archivos solo mueve un archivo normal de una carpeta escribible por el usuario (`PathRules.IsUserWritable`), con el SHA-256 apuntado, abierto sin seguir puntos de reparación.
  - Lo copia y borra el original por el mismo handle; nunca cambia permisos del original.
- **Canal:**
  - Se llama `FABX` (constante `PipeNames.Main`).
  - SDDL `D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x12019b;;;AU)`, que no da derecho a crear instancias.
  - Lleva `PIPE_REJECT_REMOTE_CLIENTS`. La primera instancia se crea con `FILE_FLAG_FIRST_PIPE_INSTANCE`.
  - Mensajes de 4 bytes de longitud (little-endian) más JSON UTF-8, de 1 MiB como máximo.
  - Una petición y una respuesta por conexión. Leer la petición tiene 5 s de plazo.
- **Carpeta de confianza:**
  - Es la del ejecutable del servicio, y en ella solo pueden escribir SYSTEM, Administradores y TrustedInstaller (`FolderAccess.OnlyAdminsCanWrite`).
  - Si no, el servicio no acepta clientes y lo dice en el historial.
  - Excepción solo para tests: `--trusted-clients <carpeta>` en modo consola con un grupo `FABX-Test-*`.
- **Textos:**
  - Todo lo que ve el usuario en la bandeja y el ayudante sale de `Texts` (es/en según `CultureInfo.CurrentUICulture`; español si el idioma es `es`, inglés en cualquier otro caso).
  - Los motivos que escribe el motor siguen en español: se muestran en "Ver detalles".
- **Interfaz:**
  - Segoe UI 9 pt y esquinas redondeadas (DWM 33 = 2).
  - Tema claro u oscuro según `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`.
  - PerMonitorV2 en el manifiesto y `AutoScaleMode.Dpi`.
  - Iconos dibujados en tiempo de ejecución, sin archivos binarios nuevos.

## Review Focus

1. **Un malware que corre como el usuario intenta aprobarse.**
   - Si se conecta al canal o se hace pasar por la bandeja, el servicio rechaza toda aprobación sin el ayudante elevado.
   - Si lanza `FABX.Approve.exe` con su propio id, sale el UAC y después una ventana elevada con su nombre y ruta, que no puede pulsar.
   - Tests en Tasks 4 y 8.
2. **El PID se reutilizó** entre la congelación y la decisión, o tras reiniciar el servicio. Nunca se reanuda ni se mata a otro. Tests en Tasks 1 y 2.
3. **"Cerrar y poner en cuarentena" sobre algo que no debe moverse:**
   - un programa de Windows (`powershell.exe`), el navegador de un grupo de depuración, un enlace duro o un junction, o un archivo cambiado desde que se congeló;
   - en esos casos no se mueve nada, se cierra igual y se dice.
   - Test en Task 2.
4. **El servicio se reinicia con programas congelados.**
   - Los que siguen congelados vuelven a avisar.
   - Los que ya no existen se quitan.
   - Test en Task 1.
5. **Bandeja sin servicio, servicio que se para u otro programa que ocupa el canal.**
   - La bandeja muestra "FABX no está en marcha", reintenta y no se cae.
   - Un servidor falso no es aceptado.
   - El servicio avisa de que le han ocupado el canal.
   - Tests en Tasks 4 y 7.

---

## Estructura de archivos

```
src/FABX.Core/
  State/FabxState.cs            (modificar) grupos, avisos de red, ids de aprobación, archivos en cuarentena
  Engine/FabxEngine.cs          (modificar) grupos, recuperar pendientes, decisiones, foto y espera
  Engine/EngineStatus.cs        la foto del estado que ve la bandeja (vistas)
  Engine/IEngineActions.cs      (modificar) ResumeFully, Kill, Unblock, QuarantineFile
  Freezing/ProcessFreezer.cs    (modificar) ResumeFully, IsFrozen, Kill
  Quarantine/FileQuarantine.cs  mover un ejecutable a la cuarentena de archivos
  Rules/PathRules.cs            (modificar) IsFolderApprovable (lista de lo permitido; sustituye a IsTooBroadToApprove)
  Ipc/Messages.cs, Ipc/PipeFraming.cs, Ipc/PipeNames.cs
  Ipc/FabxPipeServer.cs, Ipc/FabxPipeClient.cs, Ipc/PipePeers.cs, Ipc/FolderAccess.cs, Ipc/Authorization.cs
src/FABX.Service/               EngineHost sirve el canal; --trusted-clients; carpeta quarantine permitida
src/FABX.Ui/                    Texts, Theme, TrayIcons, vistas (AlertView...), ventanas WinForms
src/FABX.Tray/                  Program, TrayApp (icono, bucle de conexión), app.manifest
src/FABX.Approve/               Program, ConfirmFlow, app.manifest (requireAdministrator)
tests/FABX.Ui.Tests/            nuevo proyecto (sin administrador)
tests/FABX.TestHelper/          + comando "pipe"
```

---

### Task 1: Grupos de congelados con sus detalles, y recuperarlos al arrancar

**Files:**
- Modify: `src/FABX.Core/State/FabxState.cs`, `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/Freezing/ProcessFreezer.cs`, `src/FABX.Core/Engine/IEngineActions.cs`, `src/FABX.Core/Native/NativeMethods.cs`
- Test: `tests/FABX.Core.Tests/FabxEngineTests.cs`, `tests/FABX.Core.Tests/ProcessFreezerTests.cs`, `tests/FABX.Core.Tests/StateStoreTests.cs`

**Interfaces:**
- Produces, en `FabxState.cs`:
  - `enum FreezeKind { Other, Decoy, GuardedFile, BrowserDebug, AdminRun, QuarantinedChild }` (`[DataContract]`, `[EnumMember]`).
  - `enum MemberRole { Culprit, Launcher, Child }`.
  - `PendingFreeze` gana estos campos. Los que faltan en un estado del Plan 3 quedan vacíos: cada miembro es su propio grupo `Other`.

    | Campo | JSON | Qué es |
    |---|---|---|
    | `string Group` | `group` | `"<pid>-<ticks de arranque UTC>"` del culpable |
    | `FreezeKind Kind` | `kind` | por qué se congeló el grupo |
    | `MemberRole Role` | `role` | papel de este proceso |
    | `string? Resource` | `resource` | cebo o archivo vigilado |
    | `string? ResourceLabel` | `resourceLabel` | su etiqueta del JSON |
    | `string Sha256` | `sha256` | — |
    | `string? Signer` | `signer` | — |
    | `string SignatureState` | `signatureState` | — |
    | `int SessionId` | `sessionId` | `-1` si no se pudo leer |
- Produces, en `ProcessFreezer`:
  - `static bool ResumeFully(int pid, DateTime startUtc)` (como quedó: comprueba la hora de arranque en el propio handle, ±1 s): `NtResumeProcess` hasta que ningún hilo quede suspendido, como mucho 64 veces.
  - `static bool IsFrozen(int pid)`: todos los hilos suspendidos.
  - `static bool Kill(int pid, DateTime startUtc)` (como quedó, igual): `TerminateProcess`, código 1; nunca PID ≤ 4, FABX ni `explorer.exe` real.
  - Los hilos se recorren con `CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD)` y su cuenta se lee con `NtQueryInformationThread` clase 35.
- Produces, en `IEngineActions`: `bool ResumeFully(int pid, DateTime startUtc)`, `bool Kill(int pid, DateTime startUtc)` (como quedó; `SelfCheck` devuelve además sus avisos y el estado del firewall). `DefaultEngineActions` llama a `ProcessFreezer`.
- Reglas del motor:
  - `Freeze()` crea el grupo del culpable con su `Kind`:
    - `DecoyOpened` → `Decoy`;
    - `GuardedFileOpened` → `GuardedFile`;
    - `IncludeParent` → `BrowserDebug`, y el padre va como `Launcher`;
    - `FreezeAndWarnAdmin` → `AdminRun`;
    - motivo de hijo de programa sin internet → `QuarantinedChild`;
    - lo demás → `Other`.
  - Los descendientes entran en el mismo grupo como `Child`.
  - Un proceso congelado porque su padre está congelado (`parentFrozen`) entra en el grupo del padre, no en uno nuevo.
  - `SessionId` sale de `ProcessIdToSessionId`.
- Al arrancar (`Start`, antes de los vigilantes):
  - cada pendiente cuyo PID ya no es el mismo proceso, por hora de arranque ±1 s, se quita;
  - los demás vuelven a `_frozen` y `_acted` con `FreezeRank`, para que un evento nuevo no los congele dos veces;
  - si se quitó alguno, se guarda el estado.

- [ ] **Step 1: Tests que fallan** (`FabxEngineTests`, con `FakeActions`):
  - `A_frozen_decoy_reader_forms_a_group_with_its_details`: `Group`, `Kind == Decoy`, `Role == Culprit`, `Resource`, `ResourceLabel`, `Sha256`, `SessionId >= 0`.
  - `A_browser_debug_freeze_puts_the_launcher_in_the_browser_group`: el padre tiene `Role == Launcher`, mismo `Group`, `Kind == BrowserDebug`.
  - `A_child_of_a_frozen_process_joins_its_group`.
  - `Pending_that_is_no_longer_the_same_process_is_dropped_at_start`: estado con un pendiente cuyo PID es el de un proceso vivo con otra hora de arranque → tras `Start` ya no está.
  - `Pending_still_frozen_is_kept_at_start_and_not_frozen_again`: un TestHelper congelado de verdad → sigue; un evento nuevo del mismo proceso no añade `freeze` a `Calls`.
  - `ProcessFreezerTests.ResumeFully_thaws_a_process_suspended_twice` y `Kill_never_touches_explorer_or_fabx`.
  - `StateStoreTests.Plan3_pending_without_group_loads_as_its_own_group`.
- [ ] **Step 2:** `dotnet test tests/FABX.Core.Tests --arch x64 --filter "FullyQualifiedName~FabxEngineTests|FullyQualifiedName~ProcessFreezerTests|FullyQualifiedName~StateStoreTests"`. Expected: fallan (no compilan).
- [ ] **Step 3: Implementar** lo de Interfaces.
- [ ] **Step 4:** el mismo comando. Expected: pasan. Además pasa toda la suite sin administrador.
- [ ] **Step 5: Commit** `feat(core): frozen groups with their details, recovered at start`.

### Task 2: Decidir sobre un grupo: "Es mío" y "Cerrar y poner en cuarentena"

**Files:**
- Create: `src/FABX.Core/Quarantine/FileQuarantine.cs`
- Modify: `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/Engine/IEngineActions.cs`, `src/FABX.Core/State/FabxState.cs`, `src/FABX.Service/ServiceDirectories.cs` (la expresión `FabxFile` admite la carpeta `quarantine`)
- Test: `tests/FABX.Core.Tests/FileQuarantineTests.cs`, `FabxEngineTests.cs`

**Interfaces:**
- Produces:
  - `enum QuarantineFileResult { Moved, NotUserWritable, Changed, NotARegularFile, Missing, Failed }`.
  - `static QuarantineFileResult FileQuarantine.Move(string path, string expectedSha256, string quarantineDirectory, out string? storedAs)`.
- Cómo mueve `Move`:
  - Abre con `CreateFile(DELETE | GENERIC_READ, share read, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS)`.
  - Rechaza un punto de reparación o una carpeta (`NotARegularFile`).
  - Comprueba la ruta final con `GetFinalPathNameByHandle`.
  - Calcula el SHA-256 desde el handle (`Changed` si no coincide).
  - Copia a `<dir>\<sha256>.bin` con `FileMode.CreateNew`; si ya existe con el mismo hash, vale.
  - Borra el original con `SetFileInformationByHandle(FileDispositionInfo)` por el mismo handle.
  - Un enlace duro solo pierde ese nombre: nunca se tocan los permisos del original.
- `IEngineActions` gana `QuarantineFileResult QuarantineFile(string path, string sha256)`.
  - `DefaultEngineActions` recibe `string? quarantineDirectory`; `EngineHost` le pasa `<estado>\quarantine`.
  - Con `null` devuelve `Failed`.
- `FabxState` gana `List<QuarantinedFile> QuarantinedFiles` (`quarantinedFiles`). Cada entrada tiene `originalPath`, `sha256`, `storedAs` y `timeUtc`.
- `FabxEngine`:
  - `enum GroupOutcome { Done, NotFound }`.
  - `GroupOutcome Release(string group)`, "Es mío":
    - Según `Kind`:
      - `Decoy`: retira ese cebo (`RetireDecoyAt`).
      - `GuardedFile`: aprobación `Resource` del culpable para `Resource`.
      - `BrowserDebug`: aprobación `Resource` del `Launcher` para `DecisionEngine.BrowserDebuggingResource`.
      - `AdminRun`: aprobación `AdminRun` del culpable.
      - `QuarantinedChild` y `Other`: ninguna.
    - Las aprobaciones se hacen con `Approvals.For`, a partir de los datos del pendiente.
    - Después, `ResumeFully` de cada miembro que sigue siendo el mismo proceso, y se quita el grupo.
  - `GroupOutcome Close(string group)`:
    - `Kill` de cada miembro que sigue siendo el mismo, primero el culpable.
    - Después `QuarantineFile` solo de:
      - el culpable de `Decoy` y `GuardedFile`;
      - el `Launcher` de `BrowserDebug`.
    - Nunca de `AdminRun`, `QuarantinedChild` ni `Other`: un instalador legítimo, o un programa de Windows.
    - Se quita el grupo y se escribe una línea en el historial con el resultado: "movido a la cuarentena", o por qué no.
  - Las dos guardan el estado y suben la versión (Task 3).

- [ ] **Step 1: Tests que fallan:**
  - `FileQuarantineTests`, todos en carpetas temporales:
    - `Moves_a_regular_file_and_keeps_its_bytes`;
    - `Refuses_a_file_that_changed`;
    - `Refuses_a_junction_or_symlink`;
    - `Refuses_a_file_outside_user_folders` (`C:\Windows\System32\notepad.exe`; no se abre para escribir: `NotUserWritable` antes de abrir);
    - `A_hard_link_loses_only_its_name` (crea un enlace duro con `CreateHardLink` a un archivo temporal propio: el otro nombre sigue con el mismo contenido y la misma ACL).
  - `FabxEngineTests`:
    - `Release_of_a_decoy_group_retires_the_decoy_and_thaws_every_member`;
    - `Release_of_a_browser_debug_group_approves_the_launcher`;
    - `Release_of_an_admin_group_approves_AdminRun_and_the_program_stays_without_internet`;
    - `Close_kills_every_member_and_quarantines_only_the_culprit_file`;
    - `Close_of_a_browser_debug_group_quarantines_the_launcher_not_the_browser`;
    - `Close_never_quarantines_a_windows_program` (grupo `QuarantinedChild` de `powershell.exe`);
    - `A_member_whose_pid_was_reused_is_neither_thawed_nor_killed`;
    - `Unknown_group_is_NotFound`.
- [ ] **Step 2:** ejecutar `FileQuarantineTests|FabxEngineTests`. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** ejecutar los mismos y toda la suite sin administrador. Expected: pasan.
- [ ] **Step 5: Commit** `feat(core): release or close a frozen group, with a safe file quarantine`.

### Task 3: Programas sin internet, aprendizaje, aprobaciones y la foto del estado

**Files:**
- Create: `src/FABX.Core/Engine/EngineStatus.cs`
- Modify: `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/State/FabxState.cs`, `src/FABX.Core/State/Approvals.cs`, `src/FABX.Core/Engine/IEngineActions.cs`, `src/FABX.Core/Rules/PathRules.cs`, `src/FABX.Core/Engine/History.cs`
- Test: `FabxEngineTests.cs`, `RulesTests.cs`, `DefaultEngineActionsTests.cs`

**Interfaces:**
- `FabxState`:
  - `List<NetworkNotice> NetworkNotices` (`networkNotices`), con `id`, `imagePath`, `sha256`, `signer`, `signatureState`, `enforced` (bool), `reason`, `timeUtc` y `sessionId`. El `id` es el SHA-256, o la ruta en mayúsculas si no hay hash.
  - `Approval` gana `string Id` (`id`, GUID "N"). Al cargar, las que no lo tengan reciben uno y se guarda.
- `ApplyQuarantine`:
  - con `Blocked`, `NotEnforcing` o `Failed` añade o actualiza un aviso por `id`: uno solo aunque el programa arranque diez veces;
  - con `Unavailable` no añade ninguno.
- `IEngineActions` gana `bool Unblock(string imagePath)`, que llama a `INetworkQuarantine.Unblock`.
- **Como quedó:** `PathRules.IsFolderApprovable(string folder, IReadOnlyList<UserProfile> profiles)` sustituye a `IsTooBroadToApprove` y es una lista de lo permitido: solo la carpeta de una aplicación dentro del `AppData` de un perfil (ver `docs/diseno.md` §5.4). La lista de abajo es la idea original y ya no se usa.
- (Original) `PathRules.IsTooBroadToApprove(string folder, IReadOnlyList<UserProfile> profiles)` dice si una carpeta es demasiado general para aprobarla entera.
  - Es verdad si la carpeta es, o contiene, alguna de estas:
    - una raíz de unidad, `%TEMP%`;
    - de cada perfil: la raíz, Desktop, Documents, Downloads;
    - de cada perfil: `AppData\Roaming`, `AppData\Local`, `AppData\LocalLow`, `AppData\Local\Temp`, `AppData\Local\Programs`.
  - Una ruta que no se puede normalizar también cuenta como demasiado general.
- `FabxEngine`, decisiones sobre avisos de red:
  - `AllowOutcome AllowNetwork(string noticeId, bool wholeFolder, string? expectedImagePath)` (como quedó: la petición `allow-network` lleva `ExpectedPath`, la ruta que mostró la confirmación, y el motor devuelve `Changed` si es otra; `release-group` también la lleva y `Release` devuelve `GroupOutcome.Changed`):
    - Aprobación `Network`: por hash; con `wholeFolder`, con `Folder` = la carpeta del ejecutable, y se rechaza si no es `IsFolderApprovable`.
    - Después `Unblock` de la ruta, o de cada ruta bloqueada dentro de la carpeta.
    - Quita el hash de `QuarantinedNetwork` y las entradas en memoria de esa ruta, y quita el aviso.
  - `bool KeepBlocked(string noticeId)` quita el aviso; la regla sigue.
  - `bool CloseProgram(string noticeId, int? sessionId)` (como quedó: una bandeja solo cierra los de su sesión): `Kill` de cada proceso en cuarentena con esa ruta que sigue siendo el mismo, y de su árbol. Quita el aviso. No mueve el archivo.
- `FabxEngine`, aprendizaje y aprobaciones:
  - `void EnableFreezing()`: `FreezingEnabled = true`, guarda y lo apunta en el historial.
  - `bool RemoveApproval(string id)`.
- `EngineStatus.cs` define la foto, todas `[DataContract]`:
  - `EngineStatus`:
    - `long Version`;
    - `string EngineId` (como quedó: un GUID por motor; si cambia, el servicio se reinició y la bandeja vuelve a contar todo como nuevo);
    - `bool Learning`, `DateTime LearningEndsUtc`, `bool FreezingEnabled`;
    - `bool ProposeFreezing`: aprendizaje acabado y congelado sin activar;
    - `List<FrozenGroupView> Frozen`, `List<NetworkNoticeView> WithoutInternet`, `List<ApprovalView> Approvals`;
    - `List<AlertView> RecentAlerts`: los últimos 50 `AlertOnly`, con `long Seq`.
  - `FrozenGroupView`: `Group`, `Kind`, `Culprit` (`MemberView`), `Launcher?`, `Members`, `Reason`, `ResourceLabel`, `FrozenUtc`, `SessionId`, `QuarantinesFile` (si "Cerrar" moverá un archivo).
  - `NetworkNoticeView`: `Id`, `ImagePath`, `Signer`, `Enforced`, `Reason`, `TimeUtc`, `SessionId`, `FolderApprovable`.
- Foto y espera:
  - `EngineStatus Status(int? sessionId)`: con un `sessionId`, solo los grupos y avisos de esa sesión o con `-1`; con `null`, todo.
  - `bool WaitForChange(long afterVersion, TimeSpan timeout)`.
  - La versión sube con cada cambio de pendientes, avisos, aprobaciones, `FreezingEnabled` o alertas.
- `History`: `public sealed class HistoryEntry` (los campos de `Line`, públicos) y `IReadOnlyList<HistoryEntry> ReadLastEntries(int n)`, que se salta las líneas rotas.

- [ ] **Step 1: Tests que fallan:**
  - `A_quarantined_program_gets_one_notice_however_often_it_starts`.
  - `AllowNetwork_approves_by_hash_unblocks_and_clears_the_notice`.
  - `AllowNetwork_for_a_whole_folder_refuses_Downloads_and_unblocks_every_program_inside_an_app_folder`.
  - `CloseProgram_kills_only_the_same_process`.
  - `KeepBlocked_keeps_the_rule`.
  - `Status_of_a_session_hides_other_sessions`.
  - `WaitForChange_returns_at_the_next_freeze_and_times_out_without_one`.
  - `ProposeFreezing_after_learning_until_EnableFreezing`.
  - `Approvals_get_an_id_and_RemoveApproval_removes_it`.
  - `RulesTests.Too_broad_folders` (Theory con las rutas de la lista y una carpeta de aplicación que sí se puede).
  - `History_entries_skip_broken_lines`.
- [ ] **Step 2:** ejecutar `FabxEngineTests|RulesTests|DefaultEngineActionsTests|History`. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** los mismos y toda la suite sin administrador. Expected: pasan.
- [ ] **Step 5: Commit** `feat(core): network notices, learning proposal, approvals and the status snapshot`.

### Task 4: El canal: mensajes, servidor, cliente, verificación y permisos

**Files:**
- Create: `src/FABX.Core/Ipc/Messages.cs`, `PipeFraming.cs`, `PipeNames.cs`, `FabxPipeServer.cs`, `FabxPipeClient.cs`, `PipePeers.cs`, `FolderAccess.cs`, `Authorization.cs`
- Modify: `src/FABX.Core/Native/NativeMethods.cs`
- Test: `tests/FABX.Core.Tests/PipeTests.cs`, `tests/FABX.Core.Tests/FolderAccessTests.cs`

**Interfaces:**
- `Messages.cs`:
  - `PipeRequest`:
    - `string Op`, `string? Id`, `bool WholeFolder`;
    - `long AfterVersion` (−1 = no esperar), `int Count`.
  - `PipeResponse`:
    - `bool Ok`, `string? Error`;
    - `EngineStatus? Status`, `List<HistoryEntry>? History`.
  - Las operaciones van en la clase `Ops`, cada una con su nivel mínimo:

    | `Op` | Nivel | Qué hace |
    |---|---|---|
    | `status` | Tray | foto de la sesión del cliente (Elevated: todas); con `AfterVersion` espera hasta 25 s un cambio |
    | `history` | Tray | últimas `Count` entradas (1–500) |
    | `close-group` | Tray | `Close` |
    | `keep-blocked` | Tray | `KeepBlocked` |
    | `close-program` | Tray | `CloseProgram` |
    | `enable-freezing` | Tray | `EnableFreezing` |
    | `remove-approval` | Tray | `RemoveApproval` |
    | `release-group` | Elevated | `Release` |
    | `allow-network` | Elevated | `AllowNetwork` |

- `enum PeerLevel { Refused, Tray, Elevated }`.
- `PeerInfo(int Pid, string ImagePath, int SessionId, bool Elevated)`.
- `static PeerLevel Authorization.LevelOf(PeerInfo peer, string trustedDirectory)`:
  - `<dir>\FABX.Approve.exe` y elevado → `Elevated`;
  - `<dir>\FABX.Tray.exe`, o `FABX.Approve.exe` sin elevar → `Tray`;
  - cualquier otro → `Refused`.
- `static bool Authorization.Allows(PeerLevel level, string op)`.
- `FolderAccess.OnlyAdminsCanWrite(string path)`: ninguna ACE de permitir con derechos de escritura, anexado, borrado de hijos, `WRITE_DAC` o `WRITE_OWNER` para un SID que no sea SYSTEM, Administradores o TrustedInstaller.
  - Se ignoran las ACE solo heredables (`InheritOnly`).
  - Se mira la carpeta y cada `FABX.*.exe` que haya dentro.
- `PipePeers` (P/Invoke):
  - `PeerInfo? ClientOf(NamedPipeServerStream pipe)`:
    - `GetNamedPipeClientProcessId`, `QueryFullProcessImageName` y `ProcessIdToSessionId`;
    - `Elevated` sale del token de la propia conexión: `pipe.RunAsClient` y `WindowsIdentity.GetCurrent(TokenAccessLevels.Query, true)` en el grupo Administradores habilitado.
  - `string? ServerImageOf(NamedPipeClientStream pipe)`, con `GetNamedPipeServerProcessId`.
- `FabxPipeServer(string pipeName, Func<PipeRequest, PeerInfo, PipeResponse> handle, Func<PeerInfo, PeerLevel> level, Action<string> report)`, `IDisposable`:
  - Hasta 16 instancias, cada conexión en su hilo.
  - Si la primera instancia falla con `ERROR_ACCESS_DENIED` o `ERROR_PIPE_BUSY` (otro programa tiene el nombre), llama a `report("otro programa ocupa el canal de FABX…")` y reintenta cada minuto.
  - Un cliente `Refused` recibe `Ok=false, Error="cliente no reconocido"`.
  - Una operación sin nivel suficiente recibe `Error="necesita confirmación de Windows"`.
- `FabxPipeClient(string pipeName, string expectedServerImage)`:
  - `PipeResponse Send(PipeRequest request, TimeSpan timeout)`.
  - Abre con `PipeAccessRights.ReadData | WriteData` y `TokenImpersonationLevel.Identification`.
  - Si la imagen del servidor no es la esperada, lanza `UntrustedServerException`.
  - Sin servidor, lanza `TimeoutException` o `IOException`: la bandeja lo trata como "no está en marcha".

- [ ] **Step 1: Tests que fallan** (sin administrador; servidor y cliente en el mismo proceso, con un nombre `FABX-Test-<guid>` y un `level` inyectado):
  - `A_request_round_trips_and_status_waits_for_a_change`;
  - `Refused_client_gets_no_answer_but_the_error`;
  - `Tray_level_cannot_release_or_allow_network` (matriz completa de `Authorization.Allows`);
  - `LevelOf_needs_the_exact_image_and_elevation` (Theory: nombre parecido, otra carpeta, Approve sin elevar);
  - `A_second_program_cannot_create_an_instance_of_the_pipe` (`CreateNamedPipe` con el mismo nombre desde el test sin elevar → acceso denegado);
  - `Client_refuses_a_server_with_another_image`;
  - `Messages_over_one_MiB_are_refused`;
  - `FolderAccessTests`: una carpeta temporal → `false`; `C:\Windows\System32` → `true`.
- [ ] **Step 2:** ejecutar `PipeTests|FolderAccessTests`. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** los mismos y toda la suite sin administrador. Expected: pasan.
- [ ] **Step 5: Commit** `feat(core): the FABX pipe, with peer checks and per-level permissions`.

### Task 5: El servicio sirve el canal

**Files:**
- Modify: `src/FABX.Service/EngineHost.cs`, `src/FABX.Service/FabxService.cs`, `src/FABX.Service/Program.cs`
- Create: `src/FABX.Service/PipeHandler.cs`
- Test: `tests/FABX.Service.Tests/ConsoleModeTests.cs`, `tests/FABX.Service.Tests/PipeHandlerTests.cs`

**Interfaces:**
- `EngineHost.Start` devuelve `RunningFabx : IDisposable`, con `Engine` y `Server`, y gana `string? trustedClients = null`.
  - Arranca el servidor después del motor.
  - Si la carpeta de confianza no cumple `OnlyAdminsCanWrite` y no hay `trustedClients`, el servidor rechaza a todos. Lo escribe una vez en el historial: "la bandeja solo se conecta a un FABX instalado en Program Files".
- `PipeHandler.Handle(FabxEngine engine, History history, PipeRequest r, PeerInfo peer)`: traduce cada `Op` a la llamada del motor (Task 3).
  - Con `status`, la sesión es la del cliente, salvo con nivel `Elevated`, que ve todo.
- Modo consola:
  - `--trusted-clients <carpeta>` solo con `--firewall-group FABX-Test-…`; si no, código 1.
  - Escribe "Canal de la bandeja listo" cuando el servidor tiene su primera instancia.

- [ ] **Step 1: Tests que fallan:**
  - `PipeHandlerTests`, con un motor de `FakeActions` (acceso `internal` ya concedido):
    - `Each_op_calls_the_engine`;
    - `Status_of_a_tray_client_is_its_session`.
  - `ConsoleModeTests.Console_mode_refuses_trusted_clients_outside_tests`: Theory sin administrador, código 1.
- [ ] **Step 2:** ejecutar. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** pasan, y la suite sin administrador de los dos proyectos, uno detrás de otro.
- [ ] **Step 5: Commit** `feat(service): serve the tray pipe from the engine`.

### Task 6: FABX.Ui: textos, tema, vistas y ventanas

**Files:**
- Create: `src/FABX.Ui/FABX.Ui.csproj` (Library; referencias a `System.Windows.Forms`, `System.Drawing` y `FABX.Core`), y en ella:
  - `Texts.cs`, `Theme.cs`, `TrayIcons.cs`;
  - `Views/AlertView.cs`, `Views/NoticeView.cs`, `Views/HistoryExport.cs`, `Views/TrayState.cs`;
  - `Windows/AlertWindow.cs`, `Windows/NetworkToast.cs`, `Windows/InfoToast.cs`, `Windows/LearningPrompt.cs`, `Windows/HistoryWindow.cs`, `Windows/ConfirmWindow.cs`.
- Create: `tests/FABX.Ui.Tests/` (xUnit como los demás, añadido a `FABX.sln`), con `TextsTests.cs`, `ViewsTests.cs` y `WindowsSmokeTests.cs`.

**Interfaces:**
- `Texts`:
  - `static Texts For(CultureInfo culture)` y `static Texts Current`.
  - Una propiedad por texto. Se rellenan desde dos diccionarios (`es`, `en`) con las mismas claves.
- Textos fijos:
  - Título del aviso: "He congelado un programa sospechoso" / "I froze a suspicious program".
  - Botones: "Cerrar y poner en cuarentena", "Es mío, dejarlo seguir", "Ver detalles", "Permitir internet", "Mantener bloqueado", "Cerrar programa", "Permitir siempre esta carpeta", "Cerrarlo", "Confío".
  - Aviso de administrador (§5.4): "Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?".
  - Aviso de red: "‹programa› es nuevo y no está firmado. Lo he dejado sin internet."
  - Sin servicio: "FABX no está en marcha".
- `AlertView.From(FrozenGroupView g, Texts t)` da el título, las líneas, los dos botones con su acción y si cada uno pide UAC:

  | `Kind` | Botón que bloquea | Botón que deja pasar (UAC) | Cuerpo |
  |---|---|---|---|
  | `Decoy`, `GuardedFile`, `Other` | Cerrar y poner en cuarentena | Es mío, dejarlo seguir | §5.6: nombre, firma, ruta, "Intentó abrir: ‹etiqueta›", hora |
  | `BrowserDebug` | Cerrar y poner en cuarentena | Es mío (herramienta de programador) | "‹lanzador› abrió ‹navegador› oculto para leer tus cookies" |
  | `AdminRun` | Cerrarlo | Confío | el aviso de administrador de §5.4 |
  | `QuarantinedChild` | Cerrar | Dejarlo seguir | "‹padre› (sin internet) intentó usar ‹programa›" |

  Si `QuarantinesFile` es falso, "Cerrar y poner en cuarentena" pasa a ser "Cerrar".
- `NoticeView.From(NetworkNoticeView n, Texts t)`:
  - Con `Enforced` falso, el texto dice que sigue con internet y por qué, y no ofrece "Permitir internet".
- `HistoryExport.Write(IEnumerable<HistoryEntry>, TextWriter, string userName, string profilesRoot)`:
  - Escribe CSV con fecha local, qué pasó, programa y recurso.
  - Cambia `‹profilesRoot›\‹userName›` (y el nombre suelto en rutas) por `%USERNAME%`.
- `TrayState`, la lógica sin ventanas:
  - `TrayState.Next(EngineStatus? previous, EngineStatus? current)` da qué icono poner (`Normal`, `Attention`, `Offline`), qué grupos y avisos son nuevos (para abrir su ventana o tostada) y qué alertas nuevas mostrar.
  - Junta las alertas: como mucho una tostada cada 10 s, con "y N avisos más".
- Ventanas:
  - Delgadas: reciben su vista y devuelven la acción elegida (`event Action<string> Chosen`).
  - `AlertWindow` está siempre encima y se activa. `NetworkToast` e `InfoToast` aparecen abajo a la derecha sin quitar el foco (`ShowWithoutActivation`, `WS_EX_NOACTIVATE`) y se ocultan a los 20 s.
  - `ConfirmWindow` es la del ayudante: título, nombre, ruta, firma, hash y la consecuencia en negrita. Botones "Sí, …" y "Cancelar"; "Cancelar" es el botón por defecto.
- `TrayIcons`: escudo dibujado con GDI+ a 16, 20, 24 y 32 px. Normal en azul; `Attention` con punto rojo; `Offline` en gris.

- [ ] **Step 1: Tests que fallan:**
  - `TextsTests.Every_text_exists_in_both_languages` (por reflexión, ninguna vacía) y `Spanish_for_es_and_English_otherwise`.
  - `ViewsTests`:
    - `Alert_view_per_kind_has_the_designed_buttons` (Theory por `FreezeKind`);
    - `Close_without_file_quarantine_says_only_close`;
    - `Notice_not_enforced_does_not_offer_internet`;
    - `Export_hides_the_user_name`;
    - `TrayState_reports_new_items_once_and_offline_when_status_is_null`;
    - `Alerts_are_grouped_every_10_seconds`.
  - `WindowsSmokeTests`: cada ventana se crea y se cierra en un hilo STA sin excepciones, en los dos idiomas.
- [ ] **Step 2:** `dotnet test tests/FABX.Ui.Tests --arch x64`. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** pasan.
- [ ] **Step 5: Commit** `feat(ui): texts, theme, views and windows for the tray`.

### Task 7: FABX.Tray

**Files:**
- Create: `src/FABX.Tray/FABX.Tray.csproj` (WinExe; `ApplicationManifest` = `app.manifest` con `asInvoker` y PerMonitorV2), `Program.cs`, `TrayApp.cs`, `StatusLoop.cs`.
- Test: `tests/FABX.Ui.Tests/StatusLoopTests.cs`.

**Interfaces:**
- `Program`:
  - Mutex `Local\FABX-Tray`: si ya hay una bandeja en la sesión, sale.
  - Después, `Application.Run(new TrayApp(...))`.
- `StatusLoop(Func<PipeRequest, PipeResponse> send, Action<EngineStatus?> onStatus)`, en su propio hilo:
  - Pide `status` con `AfterVersion` = la última versión vista.
  - Si falla, llama a `onStatus(null)` y reintenta a los 2 s, 4 s, 8 s… (como mucho 30 s).
  - `UntrustedServerException` cuenta como fallo, y se apunta una sola vez en el registro de depuración (`Trace`).
- `TrayApp : ApplicationContext`:
  - `NotifyIcon` con menú: "Avisos pendientes (n)", "Programas sin internet (n)", "Historial y aprobaciones", "Activar la protección completa" (solo si `ProposeFreezing`) y "Salir de la bandeja".
  - Usa `TrayState.Next` para abrir ventanas y tostadas.
  - Las acciones de nivel Tray van por el canal.
  - Las de UAC lanzan `FABX.Approve.exe` de su misma carpeta con `UseShellExecute = true` y los argumentos de la Task 8. El error 1223 (el usuario canceló el UAC) no hace nada.
  - Pregunta por el aprendizaje como mucho una vez al día, con "Más tarde" como opción.

- [ ] **Step 1: Tests que fallan:**
  - `StatusLoopTests.Backs_off_while_the_service_is_away_and_recovers`;
  - `StatusLoopTests.Untrusted_server_counts_as_offline`.
- [ ] **Step 2:** ejecutar. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** pasan. Además se compila y se abre la bandeja a mano sin servicio: icono gris, "FABX no está en marcha". Captura para el ledger.
- [ ] **Step 5: Commit** `feat(tray): the tray app`.

### Task 8: FABX.Approve, el ayudante que confirma

**Files:**
- Create: `src/FABX.Approve/FABX.Approve.csproj` (WinExe; `app.manifest` con `requireAdministrator` y PerMonitorV2), `Program.cs`, `ConfirmFlow.cs`.
- Test: `tests/FABX.Ui.Tests/ConfirmFlowTests.cs`.

**Interfaces:**
- Argumentos: `release <grupo>` o `allow-network <id> [--folder]`. Cualquier otra cosa: código 2 sin hacer nada.
- `ConfirmFlow(Func<PipeRequest, PipeResponse> send, Func<ConfirmView, bool> askUser)`, con `int Run(string[] args)`:
  - Pide `status` (nivel `Elevated`: todas las sesiones) y busca el elemento.
  - Si no está: "Ya no está pendiente" y código 3.
  - Si está, construye el `ConfirmView` y llama a `askUser`. Solo con `true` envía `release-group` o `allow-network`.
  - Códigos: 0 hecho, 1 cancelado, 2 argumentos o error del servicio, 3 ya no está.
- No hay ningún argumento que se salte la confirmación.

- [ ] **Step 1: Tests que fallan:**
  - `ConfirmFlowTests.Nothing_is_sent_without_the_users_yes`;
  - `ConfirmFlowTests.Confirm_view_names_the_program_and_its_path`;
  - `ConfirmFlowTests.Unknown_arguments_do_nothing`;
  - `ConfirmFlowTests.Missing_item_exits_3`.
- [ ] **Step 2:** ejecutar. Expected: fallan.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4:** pasan.
- [ ] **Step 5: Commit** `feat(approve): the elevated helper that confirms approvals`.

### Task 9: Pruebas de punta a punta (administrador)

**Files:**
- Modify: `tests/FABX.TestHelper/Program.cs`, `tests/FABX.TestHelper/FABX.TestHelper.csproj` (referencia a `FABX.Core`)
- Create: `tests/FABX.Service.Tests/TrayPipeTests.cs`

**Interfaces:**
- `FABX.TestHelper pipe <servidor-esperado> <op> [id] [--folder]`:
  - Envía la petición con `FabxPipeClient`.
  - Escribe la respuesta en JSON en la salida estándar.
  - Código 0 si `Ok`.
- Preparación de cada test:
  - Copia `FABX.TestHelper.exe` y `FABX.Core.dll` a una carpeta temporal propia, con los nombres `FABX.Tray.exe` y `FABX.Approve.exe`.
  - Arranca el FABX en consola con `ConsoleArgs(...)` más `--trusted-clients <esa carpeta>`.
  - El "ladrón" es otra copia del ayudante en otra carpeta temporal, con un byte añadido al final para que tenga otro hash.

- [ ] **Step 1: Tests** (`[Trait("Category","RequiresAdmin")]`):
  - `Tray_sees_a_frozen_decoy_reader_and_closes_it_into_quarantine`: el ejecutable del ladrón desaparece de su carpeta y está en `<estado>\quarantine\<sha>.bin`.
  - `Release_is_refused_to_the_tray_and_done_by_the_elevated_helper`: con "FABX.Tray.exe" da error; con "FABX.Approve.exe" deja todos los hilos reanudados y el cebo retirado.
  - `Allow_network_removes_the_rule_of_the_test_group`: tras `allow-network`, la regla ya no está en `BlockedPaths()` del grupo de prueba.
  - Cada test descongela lo que quede en `Pending`, borra su grupo del firewall y sus carpetas.
- [ ] **Step 2:** compilar y comprobar que los tests sin administrador siguen pasando. Los de administrador se ejecutan en la ronda (Task 10).
- [ ] **Step 3: Commit** `test(service): the tray pipe end to end`.

### Task 10: Documentación, revisión y ronda de administrador

**Files:**
- Modify: `docs/diseno.md`, `CLAUDE.md`, `README.md`

- [ ] **Step 1: Documentar:**
  - `docs/diseno.md`:
    - §5.1: el canal tal como quedó (ACL, primera instancia, carpeta de confianza, niveles Tray/Elevated) y el ayudante con su ventana de confirmación;
    - §5.6: los grupos, cuándo se mueve el archivo a la cuarentena y cuándo no, y "Permitir siempre esta carpeta" con las carpetas demasiado generales;
    - §5.5: la propuesta en la bandeja.
  - `CLAUDE.md`:
    - `--trusted-clients`;
    - los nuevos proyectos y `tests/FABX.Ui.Tests` en el orden de la ronda: Core, Service y Ui, uno detrás de otro.
  - `README.md`: el estado.
- [ ] **Step 2:** revisión final de la rama (revisor fresco, el modelo más capaz) y arreglos con su test en rojo y en verde.
- [ ] **Step 3: Ronda de administrador, con permiso del usuario** (un aviso de UAC):
  - El script es el de la ronda del Plan 3, con `--blame-hang-timeout 5m`.
  - Va por proyectos: Core, luego Service.
  - Al final apunta y limpia solo lo de la ronda.
  - Tiene que pasar todo sin dejar nada.
- [ ] **Step 4: Commit** `docs: plan 4 tray and approvals in the design, CLAUDE.md and README`.

## Fuera de este plan (para no perderlo)

- **Plan 5:**
  - instalador MSI: servicio con recuperación automática, acceso directo de la bandeja en el Inicio común (nunca claves `Run`), `FABX.Approve.exe` junto a ellos en Program Files;
  - icono `.ico` y metadatos completos de los ejecutables;
  - la desinstalación llama a `--retire-decoys` y a `RemoveAll()` del grupo `FABX`, y pregunta si hay congelados pendientes;
  - dependencia del servicio de `CryptSvc` y `mpssvc`;
  - CI en GitHub Actions y la primera versión.
- **Más adelante:**
  - restaurar un archivo de la cuarentena desde el historial;
  - motivos del motor con código para traducirlos al inglés;
  - Arm64.

## Cierre del plan (decisiones de Claude y pendientes)

Ronda de administrador pasada el 2026-12-14 (Core 24/24, Service 15/15, Ui 1/1; no quedó nada congelado ni ninguna regla). Decisiones tomadas por Claude que el usuario puede cambiar:
- Cerrar un culpable mueve su archivo a la cuarentena solo si está en una carpeta del usuario, no es de SYSTEM, Administradores ni TrustedInstaller, y no es un intérprete de Windows con firma válida.
- La aprobación de una carpeta entera es una lista de lo permitido: solo la carpeta de una aplicación dentro del `AppData` de un perfil (nunca Temp, OneDrive, `Microsoft` ni `Packages`).
- "Mantener bloqueado" se recuerda; un aviso por hash guarda todas las rutas donde se vio.
- El historial y las aprobaciones los ve la bandeja de cualquier usuario del PC (FABX protege el PC entero); quitar una aprobación solo quita permisos.
- La exportación del historial cambia los nombres de usuario por `%USERNAME%`.
- Riesgos aceptados y documentados en `docs/diseno.md` §5.1: ventana superpuesta sobre la del ayudante, perfilador de .NET (`COR_PROFILER`).

Pendientes menores (aplazados, ninguno rompe la protección):
- Un test de `ProcessFreezerTests` arranca un ayudante que no usa.
- `CloseProgram` cuenta una raíz ya muerta como "en otra sesión" y puede dejar un aviso.
- Textos de documentación de `Park` y del canal poco exactos; dos tests del canal podrían fallar por tiempos.
- `PipeHandler.WaitForChange` podría dar vueltas si el motor se cierra sin la señal de parada.
- La exportación no reconoce rutas con `/`; una cuenta llamada como una palabra de ruta cambiaría la raíz; la ventana de historial mide todas las filas al redimensionar.
- Bandeja: `SetWaiting(false)` va después de `Reconcile`; los botones del historial siguen activos sin servicio; `_exiting` sin `volatile`.
- La alerta ofrece "Es mío" aunque falte el programa (el ayudante lo rechaza); reglas del sujeto duplicadas; un grupo sin sujeto solo se resuelve con "Cerrar".
- `ResumeEverythingFrozen` captura pocas excepciones y escribe en `Console.Error`.
- Permitir una carpeta entera sin firewall disponible solo reintenta la ruta pulsada; un grupo puede decir un instante "conserva internet"; `AdminBlock` se calcula dos veces.

