# FABX — Plan 2: Servicio y motor de decisión

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** El "cerebro" de FABX funcionando como servicio de Windows: lee la configuración, vigila cebos y archivos reales con ETW y oplocks, ve los procesos nuevos, decide con las reglas del diseño qué ignorar, registrar, avisar, congelar o dejar sin internet, guarda su estado y deja un historial.

**Architecture:** Toda la lógica vive en `FABX.Core`: configuración (JSON, `DataContractJsonSerializer`, sin dependencias nuevas), perfiles de usuario y expansión de rutas (el servicio corre como SYSTEM, así que `%APPDATA%` no sirve: las rutas usan `{AppData}`, `{LocalAppData}`… resueltas por cada perfil real), reglas puras y un motor de decisión sin efectos (100 % testeable), estado persistente con escritura atómica, vigilante ETW de aperturas de archivos y árbol de procesos. `FabxEngine` une todo y actúa a través de `IEngineActions`. `FABX.Service` es una envoltura fina (`ServiceBase` + modo `--console`). Plantar cebos, el firewall real, la bandeja y el instalador son Planes 3–5.

**Tech Stack:** C# sobre .NET Framework 4.8.1, `System.Runtime.Serialization` (JSON), `System.ServiceProcess`, TraceEvent (ya en uso), xUnit.

**Spec:** `docs/diseno.md` (§5.1–5.7) y resultados `docs/viabilidad.md`.

## Global Constraints

- Las de Plan 1 siguen vigentes (net481 x64, sin red, sin ofuscar/inyectar/PowerShell/`Run`/Defender, nunca datos reales del usuario en tests, código en inglés y documentación en español, tests de admin con `Category=RequiresAdmin`).
- **Ninguna lista de rutas de cebos ni de archivos vigilados dentro del ejecutable:** solo en `config/fabx.json`.
- Firma inválida = sin firma: el nombre del firmante solo cuenta si `SignatureState.Valid`.
- **Nunca se congela** un proceso de la lista `NeverFreeze` (con firma válida de Microsoft) ni el propio FABX: como mucho, aviso.
- El estado vive en `%ProgramData%\FABX` con permisos solo para SYSTEM y Administradores.
- Capas 1 y 2: durante el periodo de aprendizaje (`LearningDays`, por defecto 3) solo avisan. Capa 3: activa desde el primer día.
- Sin firewall real en este plan: `QuarantineNetwork` llega a `IEngineActions`; la implementación por defecto lo registra como "pendiente del Plan 3". El servicio de este plan no se distribuye a usuarios.

## Review Focus

1. **Configuración ausente o corrupta:** el servicio arranca igual con una configuración mínima segura (sin cebos, con la lista `NeverFreeze`), y lo deja escrito en el historial. → test en Task 1.
2. **Estado corrupto o a medio escribir** (corte de luz): se guarda una copia del archivo dañado, se empieza con estado limpio, y nunca se cae. → test en Task 4.
3. **PID reutilizado:** un evento de un proceso que ya terminó no congela a otro proceso nuevo con el mismo número. → test en Task 8.
4. **Ráfaga:** un ladrón que abre 50 cebos produce **una** congelación y **un** aviso, no 50. → test en Task 8.
5. **Usuario con tildes y espacios** ("José Núñez") y varios perfiles de usuario en el PC: las rutas se expanden y se comparan bien. → tests en Tasks 2 y 6.

---

## Estructura de archivos

```
src/FABX.Core/
  Config/FabxConfig.cs          modelo de configuración (DataContract) + SafeDefault()
  Config/ConfigLoader.cs        cargar JSON sin lanzar nunca
  Config/UserProfiles.cs        perfiles reales del PC (registro ProfileList)
  Config/PathPattern.cs         {AppData}/{LocalAppData}/{UserProfile}/{Desktop} y '*' por segmento
  Rules/PathRules.cs            ¿ruta escribible por el usuario?
  Rules/ProcessRules.cs         NeverFreeze, LogOnly, ScriptHosts, dueños legítimos
  State/FabxState.cs            modelo de estado (DataContract)
  State/StateStore.cs           cargar/guardar atómico, copia de corruptos
  State/Approvals.cs            consultas de aprobaciones
  Engine/SecurityEvents.cs      DecoyOpened, GuardedFileOpened, ProcessStarted
  Engine/Decision.cs            Verdict, Decision
  Engine/DecisionEngine.cs      reglas del diseño, sin efectos
  Engine/ProcessTree.cs         padres/hijos con protección contra PID reutilizado
  Engine/IEngineActions.cs      Freeze / QuarantineNetwork / Alert + DefaultEngineActions
  Engine/History.cs             historial JSON Lines con rotación
  Engine/FabxEngine.cs          une vigilantes, reglas, estado y acciones
  Watching/FileOpenWatcher.cs   ETW de aperturas de archivos (de la prueba de viabilidad a Core)
  Identity/ProcessIdentity.cs   (modificar) + IsElevated
  Processes/ProcessStartWatcher.cs (modificar) + ProcessStopped
src/FABX.Service/
  FABX.Service.csproj, Program.cs, FabxService.cs, ServiceDirectories.cs
  config/fabx.json              lista inicial de cebos, archivos vigilados y dueños
tests/FABX.Core.Tests/          un archivo de tests por clase nueva
tests/FABX.Service.Tests/       directorios con permisos y prueba de humo en modo consola
```

---

### Task 1: Configuración

**Files:**
- Create: `src/FABX.Core/Config/FabxConfig.cs`, `src/FABX.Core/Config/ConfigLoader.cs`
- Modify: `tests/FABX.Core.Tests/Infrastructure.cs` (+ `TempFiles.NewDir(string relative) -> string`, crea y devuelve una carpeta temporal propia)
- Test: `tests/FABX.Core.Tests/ConfigLoaderTests.cs`

**Interfaces:**
- Produces (todas `[DataContract]`, propiedades `[DataMember]` con nombres camelCase en JSON):
  - `DecoySpec { string Path; string Label; bool Hidden }`
  - `OwnerSpec { string Signer; string ExeName }`
  - `GuardedFileSpec { string Path; string Label; List<OwnerSpec> Owners }`
  - `ProcessMatch { string ExeName; string Signer }`
  - `FabxConfig { List<DecoySpec> Decoys; List<GuardedFileSpec> GuardedFiles; List<ProcessMatch> NeverFreeze; List<ProcessMatch> LogOnly; List<string> ScriptHosts; int LearningDays = 3; int HoldTimeoutMs = 1500 }` y `static FabxConfig SafeDefault()` (sin cebos ni archivos; `NeverFreeze` = csrss, lsass, winlogon, wininit, services, smss, svchost, explorer, dwm, fontdrvhost, todos con Signer `"Microsoft Windows"`; `ScriptHosts` = powershell, pwsh, cmd, curl, wscript, cscript, mshta, rundll32, regsvr32, RegAsm, MSBuild, InstallUtil, AppLaunch, certutil, bitsadmin `.exe`).
  - `sealed record ConfigLoadResult(FabxConfig Config, string? Error)`; `static ConfigLoadResult ConfigLoader.Load(string path)` — nunca lanza. Ausente o JSON inválido → `SafeDefault()` + `Error`. Listas nulas en el JSON → vacías; listas `NeverFreeze`/`ScriptHosts` vacías → las de `SafeDefault()`. `LearningDays` < 0 → 3; `HoldTimeoutMs` fuera de 100–30000 → 1500.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Loads_a_valid_file()
{   var f = TempFiles.NewFile("fabx.json", "{\"decoys\":[{\"path\":\"{AppData}\\\\Exodus\\\\seed.seco\",\"label\":\"cartera Exodus\",\"hidden\":false}],\"learningDays\":5}");
    var r = ConfigLoader.Load(f);
    Assert.Null(r.Error);
    Assert.Equal(@"{AppData}\Exodus\seed.seco", r.Config.Decoys.Single().Path);
    Assert.Equal(5, r.Config.LearningDays);
    Assert.Contains(r.Config.NeverFreeze, m => m.ExeName == "lsass.exe"); }   // defaults filled

[Fact] public void Missing_file_gives_safe_default_and_error()   // Review Focus 1
{   var r = ConfigLoader.Load(TempFiles.NewPath("nope.json"));
    Assert.NotNull(r.Error); Assert.Empty(r.Config.Decoys); Assert.NotEmpty(r.Config.NeverFreeze); }

[Fact] public void Corrupt_file_gives_safe_default_and_error()   // Review Focus 1
{   var r = ConfigLoader.Load(TempFiles.NewFile("bad.json", "{ esto no es json"));
    Assert.NotNull(r.Error); Assert.Empty(r.Config.GuardedFiles); }

[Fact] public void Out_of_range_numbers_are_clamped()
{   var r = ConfigLoader.Load(TempFiles.NewFile("x.json", "{\"learningDays\":-2,\"holdTimeoutMs\":999999}"));
    Assert.Equal(3, r.Config.LearningDays); Assert.Equal(1500, r.Config.HoldTimeoutMs); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~ConfigLoader"` → FAIL (no compila).
- [ ] **Step 3: Implementar** `FabxConfig`, `ConfigLoader`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): configuration model and safe loader`.

---

### Task 2: Perfiles de usuario y expansión de rutas

**Files:**
- Create: `src/FABX.Core/Config/UserProfiles.cs`, `src/FABX.Core/Config/PathPattern.cs`
- Test: `tests/FABX.Core.Tests/PathPatternTests.cs`

**Interfaces:**
- Produces: `sealed record UserProfile(string Sid, string ProfileDir)`; `static IReadOnlyList<UserProfile> UserProfiles.Enumerate()` — de `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList`, solo SIDs `S-1-5-21-*` cuya carpeta existe.
- Produces: `static IReadOnlyList<string> PathPattern.Expand(string pattern, UserProfile profile)` — sustituye `{UserProfile}` = ProfileDir, `{AppData}` = ProfileDir\AppData\Roaming, `{LocalAppData}` = ProfileDir\AppData\Local, `{Desktop}` = ProfileDir\Desktop (y además ProfileDir\OneDrive\Desktop si existe → dos resultados). Un `*` ocupa un segmento entero (carpeta o archivo, p. ej. `User Data\*\Login Data` o `leveldb\*.ldb`) y se expande enumerando lo que existe; sin `*` devuelve la ruta tal cual aunque no exista (para cebos que se crearán). Nunca lanza (carpetas sin permiso se saltan). Rutas devueltas con `Path.GetFullPath`.
- Produces: `static IReadOnlyList<string> PathPattern.ExpandForAll(string pattern, IEnumerable<UserProfile> profiles)`.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Expands_tokens_for_a_profile_with_spanish_name()   // Review Focus 5
{   var p = NewProfile("José Núñez");
    var r = PathPattern.Expand(@"{AppData}\Exodus\seed.seco", p).Single();
    Assert.Equal(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\seed.seco"), r); }

[Fact] public void Star_segment_matches_existing_subfolders_only()
{   var profile = NewProfile("ana");   // helper: carpeta temporal con AppData\Local\Google\Chrome\User Data\{Default,Profile 1}\Login Data
    var r = PathPattern.Expand(@"{LocalAppData}\Google\Chrome\User Data\*\Login Data", profile);
    Assert.Equal(2, r.Count);
    Assert.All(r, x => Assert.EndsWith(@"\Login Data", x)); }

[Fact] public void Star_in_file_name_matches_files()
{   var profile = NewProfile("ana", @"AppData\Roaming\discord\Local Storage\leveldb\000003.ldb", @"AppData\Roaming\discord\Local Storage\leveldb\LOG");
    var r = PathPattern.Expand(@"{AppData}\discord\Local Storage\leveldb\*.ldb", profile);
    Assert.Single(r); }

[Fact] public void Desktop_includes_onedrive_desktop_when_present()
{   var profile = NewProfile("ana", @"OneDrive\Desktop\keep.txt");
    Assert.Equal(2, PathPattern.Expand(@"{Desktop}\contraseñas.txt", profile).Count); }

[Fact] public void Several_profiles_expand_independently()   // Review Focus 5
{   var a = NewProfile("ana"); var b = NewProfile("José Núñez");
    var r = PathPattern.ExpandForAll(@"{AppData}\Electrum\wallets\default_wallet", new[] { a, b });
    Assert.Equal(2, r.Count); }

[Fact] public void Real_profiles_include_the_current_user()
{   Assert.Contains(UserProfiles.Enumerate(), p => string.Equals(p.ProfileDir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase)); }
```
(Helper `NewProfile(string name, params string[] files)` en el proyecto de tests: crea `TempFiles` `Users\<name>` con esos archivos y devuelve el `UserProfile`.)

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~PathPattern"` → FAIL.
- [ ] **Step 3: Implementar** `UserProfiles`, `PathPattern`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): user profiles and path patterns`.

---

### Task 3: Reglas de rutas y procesos

**Files:**
- Create: `src/FABX.Core/Rules/PathRules.cs`, `src/FABX.Core/Rules/ProcessRules.cs`
- Modify: `src/FABX.Core/Identity/ProcessIdentity.cs` (+ `bool IsElevated`, leído con `OpenProcessToken`/`GetTokenInformation(TokenElevation)` sobre el handle limitado; `false` si no se puede leer)
- Modify: `src/FABX.Core/Freezing/ProcessFreezer.cs` (+ última línea de defensa: rechaza también procesos marcados como críticos por Windows, `IsProcessCritical`, y `explorer.exe`)
- Test: `tests/FABX.Core.Tests/RulesTests.cs`, añadir a `ProcessIdentityTests.cs` y `ProcessFreezerTests.cs`

**Interfaces:**
- Produces: `static bool PathRules.IsUserWritable(string imagePath)` — `true` salvo que esté bajo `%WINDIR%`, `%ProgramFiles%` o `%ProgramFiles(x86)%` (ProgramData **sí** cuenta como escribible: allí dejan cosas muchos ladrones). Ruta vacía → `true`.
- Produces: `static bool ProcessRules.Matches(ProcessMatch m, ProcessIdentity who)` — nombre de ejecutable igual (sin mayúsculas) **y** `Signature.State == Valid` **y** firmante igual. `static bool ProcessRules.IsOwner(GuardedFileSpec spec, ProcessIdentity who)` — algún `OwnerSpec` cumple lo mismo. `static bool ProcessRules.IsScriptHost(FabxConfig c, ProcessIdentity who)` — por nombre de ejecutable.
- Produces: `ProcessIdentity.IsElevated` (nueva propiedad del record, al final).

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Theory]
[InlineData(@"C:\Users\ana\Downloads\Hack Launcher.exe", true)]
[InlineData(@"C:\ProgramData\x\miner.exe", true)]
[InlineData(@"E:\usb\tool.exe", true)]
[InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
[InlineData(@"C:\Windows\System32\cmd.exe", false)]
public void User_writable_paths(string path, bool expected) => Assert.Equal(expected, PathRules.IsUserWritable(path));

[Fact] public void Owner_needs_valid_signature_signer_and_name()
{   var spec = new GuardedFileSpec { Owners = { new OwnerSpec { Signer = "Google LLC", ExeName = "chrome.exe" } } };
    Assert.True(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Valid, "Google LLC")));
    Assert.False(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Invalid, "Google LLC")));   // self-signed "Google LLC"
    Assert.False(ProcessRules.IsOwner(spec, Who("chrome.exe", SignatureState.Unsigned, null)));
    Assert.False(ProcessRules.IsOwner(spec, Who("chrome_proxy.exe", SignatureState.Valid, "Google LLC"))); }

[Fact] public void Never_freeze_match_requires_microsoft_signature()
{   var m = new ProcessMatch { ExeName = "lsass.exe", Signer = "Microsoft Windows" };
    Assert.True(ProcessRules.Matches(m, Who("LSASS.EXE", SignatureState.Valid, "Microsoft Windows")));
    Assert.False(ProcessRules.Matches(m, Who("lsass.exe", SignatureState.Unsigned, null))); }   // a fake lsass in Downloads

[Fact] public void Current_test_process_is_not_elevated_unless_admin()
{   Assert.Equal(Elevation.IsElevated(), ProcessIdentity.Capture(Process.GetCurrentProcess().Id)!.IsElevated); }

[Fact] public void Freezer_refuses_explorer()
{   var explorer = Process.GetProcessesByName("explorer").FirstOrDefault();
    if (explorer is null) return;   // no shell (CI): nothing to check
    Assert.False(ProcessFreezer.Suspend(explorer.Id)); }
```
(Helper `Who(name, state, signer)`: `ProcessIdentity` con `ImagePath = @"C:\x\" + name`.)

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~Rules|FullyQualifiedName~ProcessIdentity|FullyQualifiedName~ProcessFreezer"` → FAIL.
- [ ] **Step 3: Implementar** reglas, `IsElevated`, defensa extra del congelador.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): path and process rules`.

---

### Task 4: Estado persistente y aprobaciones

**Files:**
- Create: `src/FABX.Core/State/FabxState.cs`, `src/FABX.Core/State/StateStore.cs`, `src/FABX.Core/State/Approvals.cs`
- Test: `tests/FABX.Core.Tests/StateStoreTests.cs`, `tests/FABX.Core.Tests/ApprovalsTests.cs`

**Interfaces:**
- Produces (`[DataContract]`): `enum ApprovalKind { Resource, Network, AdminRun }`; `Approval { ApprovalKind Kind; string? Resource; string? Sha256; string? Signer; string? ExeName; string? Folder; DateTime CreatedUtc }`; `PendingFreeze { int Pid; DateTime StartTimeUtc; string ImagePath; string Reason; DateTime FrozenUtc }`; `CreatedItem { string Path; string Sha256; DateTime CreatedUtc }`; `FabxState { DateTime InstalledUtc; List<Approval> Approvals; List<PendingFreeze> Pending; List<CreatedItem> Inventory; List<string> QuarantinedNetwork /* sha256 */ }`.
- Produces: `sealed class StateStore` con `StateStore(string directory)`, `FabxState Load()`, `void Save(FabxState state)`, `string? LastLoadError { get; }`. Archivo `state.json`. Guardar = escribir `state.json.tmp` + `File.Replace` (o `File.Move` si no existe). Cargar corrupto → renombrar a `state.corrupt-<yyyyMMddHHmmss>.json`, devolver estado nuevo con `InstalledUtc = ahora`, `LastLoadError` con el motivo. Ausente → estado nuevo sin error. Nunca lanza en `Load`; `Save` lanza solo si el disco falla. Seguro entre hilos.
- Produces: `static bool Approvals.IsApproved(FabxState s, ApprovalKind kind, ProcessIdentity who, string? resource)` — firmado válido: coincide `Signer`+`ExeName` (y `Resource` si se pasa); sin firma o inválido: coincide `Sha256` (y `Resource`); `Network` además acepta `Folder` si `who.ImagePath` está dentro. `static Approval Approvals.For(ApprovalKind kind, ProcessIdentity who, string? resource)` crea la aprobación correcta según la firma.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Save_then_load_roundtrips()
{   var dir = TempFiles.NewDir("state"); var store = new StateStore(dir);
    var s = store.Load(); s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Sha256 = "AB" }); store.Save(s);
    Assert.Single(new StateStore(dir).Load().Approvals); }

[Fact] public void Corrupt_state_is_kept_aside_and_replaced()   // Review Focus 2
{   var dir = TempFiles.NewDir("state"); File.WriteAllText(Path.Combine(dir, "state.json"), "{ medio escri");
    var store = new StateStore(dir); var s = store.Load();
    Assert.NotNull(store.LastLoadError); Assert.Empty(s.Approvals);
    Assert.Single(Directory.GetFiles(dir, "state.corrupt-*.json")); }

[Fact] public void Leftover_tmp_file_does_not_break_loading()   // Review Focus 2 (corte de luz a mitad de Save)
{   var dir = TempFiles.NewDir("state"); var store = new StateStore(dir); store.Save(store.Load());
    File.WriteAllText(Path.Combine(dir, "state.json.tmp"), "basura");
    var again = new StateStore(dir); again.Load();
    Assert.Null(again.LastLoadError); }

[Fact] public void Unsigned_approval_is_by_hash_and_signed_by_publisher()
{   var s = new FabxState();
    s.Approvals.Add(Approvals.For(ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "AA"), null));
    s.Approvals.Add(Approvals.For(ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Login Data"));
    Assert.True(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "AA"), null));
    Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned("tool.exe", sha: "BB"), null));   // updated file → ask again
    Assert.True(Approvals.IsApproved(s, ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Login Data"));
    Assert.False(Approvals.IsApproved(s, ApprovalKind.Resource, WhoSigned("backup.exe", "Acme Inc."), @"C:\x\Cookies")); }

[Fact] public void Folder_approval_covers_network_for_files_inside()
{   var s = new FabxState(); s.Approvals.Add(new Approval { Kind = ApprovalKind.Network, Folder = @"C:\Users\ana\Tools" });
    Assert.True(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned(@"C:\Users\ana\Tools\v2\a.exe", sha: "CC"), null));
    Assert.False(Approvals.IsApproved(s, ApprovalKind.Network, WhoUnsigned(@"C:\Users\ana\ToolsEvil\a.exe", sha: "CC"), null)); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~StateStore|FullyQualifiedName~Approvals"` → FAIL.
- [ ] **Step 3: Implementar** modelo, `StateStore`, `Approvals`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): persistent state and approvals`.

---

### Task 5: Motor de decisión

**Files:**
- Create: `src/FABX.Core/Engine/SecurityEvents.cs`, `src/FABX.Core/Engine/Decision.cs`, `src/FABX.Core/Engine/DecisionEngine.cs`
- Test: `tests/FABX.Core.Tests/DecisionEngineTests.cs`

**Interfaces:**
- Produces: `abstract record SecurityEvent(int Pid, DateTime TimeUtc)`; `sealed record DecoyOpened(int Pid, DateTime TimeUtc, string Path, string Label) : SecurityEvent`; `sealed record GuardedFileOpened(int Pid, DateTime TimeUtc, string Path, GuardedFileSpec Spec) : SecurityEvent`; `sealed record ProcessStarted(int Pid, DateTime TimeUtc, int ParentPid) : SecurityEvent`.
- Produces: `enum Verdict { Ignore, LogOnly, AlertOnly, Freeze, FreezeAndWarnAdmin, QuarantineNetwork }`; `sealed record Decision(Verdict Verdict, string Reason)`.
- Produces: `sealed class DecisionEngine` con `DecisionEngine(FabxConfig config, int ownPid)` y `Decision Decide(SecurityEvent e, ProcessIdentity who, FabxState state, DateTime nowUtc, bool parentQuarantined)`. `static bool DecisionEngine.InLearning(FabxState s, FabxConfig c, DateTime nowUtc)`.
- Reglas, en este orden (la primera que aplica gana):
  1. `who.Pid == ownPid` → `Ignore`.
  2. `NeverFreeze` coincide → `AlertOnly` para cebos/archivos, `Ignore` para `ProcessStarted`.
  3. `LogOnly` coincide → `LogOnly`.
  4. `DecoyOpened`: aprobado (`Resource`, path) → `LogOnly`; aprendizaje → `AlertOnly`; si no → `Freeze`.
  5. `GuardedFileOpened`: dueño → `Ignore`; aprobado → `LogOnly`; aprendizaje → `AlertOnly`; si no → `Freeze`.
  6. `ProcessStarted`: `parentQuarantined` y script host → `Freeze`; firma válida → `Ignore`; elevado sin firma válida y no aprobado `AdminRun` → `FreezeAndWarnAdmin`; sin firma válida, ruta escribible y no aprobado `Network` → `QuarantineNetwork`; si no → `Ignore`.
  - `Reason`: texto corto en español para el historial (p. ej. "abrió un cebo: cartera Exodus").

- [ ] **Step 1: Escribir los tests que fallan** (una prueba por fila de la tabla; nombres y valores exactos)

```csharp
[Fact] public void Own_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Decoy(pid: OwnPid), Unsigned(pid: OwnPid), NotLearning(), Now, false).Verdict);
[Fact] public void Critical_windows_process_is_never_frozen_only_alerted() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Ms("csrss.exe"), NotLearning(), Now, false).Verdict);
[Fact] public void Defender_reading_a_decoy_is_only_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(), Signed("MsMpEng.exe", "Microsoft Windows Publisher"), NotLearning(), Now, false).Verdict);
[Fact] public void Unknown_process_opening_a_decoy_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Unsigned("Hack Launcher.exe"), NotLearning(), Now, false).Verdict);
[Fact] public void Signed_unknown_app_opening_a_decoy_is_frozen_too() => Assert.Equal(Verdict.Freeze, Engine().Decide(Decoy(), Signed("cmd.exe", "Microsoft Windows"), NotLearning(), Now, false).Verdict);
[Fact] public void During_learning_decoys_only_alert() => Assert.Equal(Verdict.AlertOnly, Engine().Decide(Decoy(), Unsigned("x.exe"), Learning(), Now, false).Verdict);
[Fact] public void Approved_decoy_reader_is_logged() => Assert.Equal(Verdict.LogOnly, Engine().Decide(Decoy(path: P), Signed("backup.exe", "Acme"), WithApproval(ApprovalKind.Resource, Signed("backup.exe", "Acme"), P), Now, false).Verdict);
[Fact] public void Owner_reading_its_own_file_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(ChromeLoginData(), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);
[Fact] public void Powershell_copying_browser_passwords_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Signed("powershell.exe", "Microsoft Windows"), NotLearning(), Now, false).Verdict);
[Fact] public void Fake_chrome_with_invalid_signature_is_not_an_owner() => Assert.Equal(Verdict.Freeze, Engine().Decide(ChromeLoginData(), Invalid("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);
[Fact] public void Signed_new_process_is_ignored() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Signed("RobloxPlayerBeta.exe", "Roblox Corporation"), NotLearning(), Now, false).Verdict);
[Fact] public void Unsigned_new_program_in_downloads_loses_internet() => Assert.Equal(Verdict.QuarantineNetwork, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\Hack Launcher.exe"), NotLearning(), Now, false).Verdict);
[Fact] public void Quarantine_applies_during_learning_too() => Assert.Equal(Verdict.QuarantineNetwork, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\a.exe"), Learning(), Now, false).Verdict);
[Fact] public void Approved_unsigned_program_keeps_internet() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\a.exe", sha: "AA"), WithApproval(ApprovalKind.Network, Unsigned(@"C:\Users\ana\a.exe", sha: "AA"), null), Now, false).Verdict);
[Fact] public void Unsigned_program_in_program_files_is_left_alone() => Assert.Equal(Verdict.Ignore, Engine().Decide(Started(), Unsigned(@"C:\Program Files\Old\old.exe"), NotLearning(), Now, false).Verdict);
[Fact] public void Unsigned_elevated_program_is_frozen_with_admin_warning() => Assert.Equal(Verdict.FreezeAndWarnAdmin, Engine().Decide(Started(), Unsigned(@"C:\Users\ana\Downloads\x.exe", elevated: true), NotLearning(), Now, false).Verdict);
[Fact] public void Script_host_started_by_quarantined_program_is_frozen() => Assert.Equal(Verdict.Freeze, Engine().Decide(Started(), Signed("powershell.exe", "Microsoft Windows", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), NotLearning(), Now, parentQuarantined: true).Verdict);
[Fact] public void Learning_lasts_learning_days()
{   var s = new FabxState { InstalledUtc = Now.AddDays(-2.9) }; Assert.True(DecisionEngine.InLearning(s, new FabxConfig { LearningDays = 3 }, Now));
    s.InstalledUtc = Now.AddDays(-3.1); Assert.False(DecisionEngine.InLearning(s, new FabxConfig { LearningDays = 3 }, Now)); }
```
(Helpers en el test: `Engine()` con `SafeDefault()` + `LogOnly` de Defender + un `GuardedFileSpec` de Chrome (`Google LLC`/`chrome.exe`); `Decoy`, `ChromeLoginData`, `Started`, `Unsigned`, `Signed`, `Invalid`, `Ms`, `Learning`, `NotLearning`, `WithApproval`.)

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~DecisionEngine"` → FAIL.
- [ ] **Step 3: Implementar** eventos, decisión y motor.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): decision engine`.

---

### Task 6: Vigilante ETW de aperturas de archivos

**Files:**
- Create: `src/FABX.Core/Watching/FileOpenWatcher.cs`
- Test: `tests/FABX.Core.Tests/FileOpenWatcherTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Produces: `sealed record FileOpenEvent(int Pid, string Path, DateTime ReceivedUtc)`.
- Produces: `sealed class FileOpenWatcher : IDisposable` con `FileOpenWatcher(string sessionName = "FABX-FileOpen")`, `void SetWatched(IEnumerable<string> paths)`, `event Action<FileOpenEvent> FileOpened`, `event Action<Exception> Error`, `void Start()`. Sesión ETW privada con el proveedor de núcleo `FileIOInit` (habilitado **antes** de tocar `Source`, como en la prueba de viabilidad), vaciado cada 20 ms, comparación de rutas con `GetFullPath` sin distinguir mayúsculas, descarta el PID propio, `Dispose` idempotente, todo con captura de errores (como los vigilantes del Plan 1 tras la revisión).

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Reports_who_opened_a_watched_file_with_spanish_path()   // Review Focus 5
{   Elevation.RequireAdmin();
    var f = TempFiles.NewFile(@"José Núñez\AppData\Roaming\Exodus\seed.seco");
    var got = new BlockingCollection<FileOpenEvent>();
    using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
    w.SetWatched(new[] { f }); w.FileOpened += got.Add; w.Start(); Thread.Sleep(500);
    using var p = TestHelper.Start("open", f, TempFiles.NewPath()); p.WaitForExit();
    Assert.True(TryTakeFor(got, p.Id, TimeSpan.FromSeconds(2), out var e));
    Assert.Equal(f, e!.Path, StringComparer.OrdinalIgnoreCase); }

[Fact, Trait("Category","RequiresAdmin")]
public void Ignores_unwatched_files_and_its_own_opens()
{   Elevation.RequireAdmin();
    var watched = TempFiles.NewFile("watched.txt"); var other = TempFiles.NewFile("other.txt");
    var got = new BlockingCollection<FileOpenEvent>();
    using var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N"));
    w.SetWatched(new[] { watched }); w.FileOpened += got.Add; w.Start(); Thread.Sleep(500);
    File.ReadAllBytes(watched);   // our own process
    using var p = TestHelper.Start("open", other, TempFiles.NewPath()); p.WaitForExit();
    Assert.False(got.TryTake(out _, 1000)); }

[Fact] public void Can_be_disposed_twice()
{   var w = new FileOpenWatcher("FABX-Test-" + Guid.NewGuid().ToString("N")); w.Dispose(); w.Dispose(); }
```

- [ ] **Step 2: Ejecutar** sin elevar `bash .superpowers/run-tests.sh "FullyQualifiedName~FileOpenWatcher"` → FAIL (no compila).
- [ ] **Step 3: Implementar** `FileOpenWatcher` (pasar la lógica de `src/FABX.Spikes/FileEtw.cs`).
- [ ] **Step 4: Ejecutar** sin elevar → el test no-admin PASS; los de admin se verifican en la ejecución elevada de Task 9.
- [ ] **Step 5: Commit** `feat(core): ETW file-open watcher`.

---

### Task 7: Árbol de procesos y fin de procesos

**Files:**
- Create: `src/FABX.Core/Engine/ProcessTree.cs`
- Modify: `src/FABX.Core/Processes/ProcessStartWatcher.cs` (+ `event Action<ProcessStopEvent> ProcessStopped`, evento ID 2 del mismo proveedor; `sealed record ProcessStopEvent(int Pid, DateTime ReceivedUtc)`)
- Test: `tests/FABX.Core.Tests/ProcessTreeTests.cs`

**Interfaces:**
- Produces: `sealed class ProcessTree` con `void Started(int pid, int parentPid, DateTime startUtc)`, `void Stopped(int pid)`, `IReadOnlyList<int> Descendants(int pid)` (hijos, nietos…; un hijo solo cuenta si empezó después que su padre, para no confundir un PID reutilizado), `bool TryGetParent(int pid, out int parentPid)`. Seguro entre hilos.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Descendants_include_grandchildren()
{   var t = new ProcessTree(); t.Started(10, 1, T(0)); t.Started(20, 10, T(1)); t.Started(30, 20, T(2)); t.Started(40, 1, T(3));
    Assert.Equal(new[] { 20, 30 }, t.Descendants(10).OrderBy(x => x)); }

[Fact] public void Reused_parent_pid_does_not_adopt_older_processes()
{   var t = new ProcessTree(); t.Started(20, 10, T(1));   // child of an old process 10
    t.Stopped(10); t.Started(10, 1, T(5));               // pid 10 reused later
    Assert.Empty(t.Descendants(10)); }

[Fact] public void Stopped_processes_leave_the_tree()
{   var t = new ProcessTree(); t.Started(10, 1, T(0)); t.Started(20, 10, T(1)); t.Stopped(20);
    Assert.Empty(t.Descendants(10)); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~ProcessTree"` → FAIL.
- [ ] **Step 3: Implementar** `ProcessTree` y `ProcessStopped`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): process tree`.

---

### Task 8: Acciones, historial y motor completo (`FabxEngine`)

**Files:**
- Create: `src/FABX.Core/Engine/IEngineActions.cs`, `src/FABX.Core/Engine/History.cs`, `src/FABX.Core/Engine/FabxEngine.cs`
- Test: `tests/FABX.Core.Tests/FabxEngineTests.cs` (lógica con acciones falsas, sin admin) y `tests/FABX.Core.Tests/FabxEngineIntegrationTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Produces: `sealed record EngineAlert(Verdict Verdict, string Reason, ProcessIdentity Who, string? Resource, DateTime TimeUtc)`; `interface IEngineActions { bool Freeze(IReadOnlyList<int> pids); void QuarantineNetwork(ProcessIdentity who); void Alert(EngineAlert alert); }`; `sealed class DefaultEngineActions : IEngineActions` (congela con `ProcessFreezer`; red → escribe en el historial "cuarentena de red pendiente del Plan 3"; avisos → historial).
- Produces: `sealed class History` con `History(string directory)`, `void Append(EngineAlert a)` (una línea JSON por aviso en `history.jsonl`, rota a `history.1.jsonl` al pasar de 1 MB, guarda 3), `IReadOnlyList<string> ReadLast(int n)`.
- Produces: `sealed class FabxEngine : IDisposable` con `FabxEngine(FabxConfig config, StateStore store, IEngineActions actions, EngineOptions options)` donde `sealed record EngineOptions(string FileSessionName, string ProcessSessionName, IReadOnlyList<UserProfile> Profiles, string? ConfigError = null)`; `void Start()`; `void Handle(SecurityEvent e, ProcessIdentity? who)` (público para tests: aplica `Decide` y acciones). `Start` resuelve rutas de cebos y archivos vigilados para los perfiles, arranca `ProcessStartWatcher`, `FileOpenWatcher` y un `OplockGuard` por cada cebo **que exista** (crearlos es Plan 3); su `onBreak` espera hasta `HoldTimeoutMs` el `FileOpenEvent` de ese cebo de un PID ajeno y, si llega, decide y congela **antes** de liberar.
- Reglas del motor (no del `DecisionEngine`):
  - Identidad con `ProcessIdentity.Capture(pid, notStartedAfterUtc: e.TimeUtc)`; si es `null` (proceso ido o PID reutilizado) → historial "proceso ya terminado", sin acciones (Review Focus 3).
  - Cada proceso (PID + hora de inicio) se congela y avisa **una sola vez**; eventos posteriores del mismo proceso se ignoran (Review Focus 4).
  - `Freeze`/`FreezeAndWarnAdmin` congelan el proceso **y sus descendientes** (`ProcessTree`) y lo añaden a `state.Pending`.
  - `QuarantineNetwork` añade el SHA-256 a `state.QuarantinedNetwork` (para la regla de hijos en cuarentena) y llama a la acción.
  - Al arrancar, si `ConfigLoader` o `StateStore` dieron error, se escribe un aviso en el historial (Review Focus 1–2).

- [ ] **Step 1: Escribir los tests que fallan (sin admin, con `FakeActions` que registra llamadas)**

```csharp
[Fact] public void Burst_of_decoy_opens_freezes_and_alerts_once()   // Review Focus 4
{   var (engine, fake) = NewEngine();
    using var p = TestHelper.Start("wait");
    var who = ProcessIdentity.Capture(p.Id)!;
    for (var i = 0; i < 50; i++) engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, $@"C:\cebo{i}", "cebo"), who);
    Assert.Single(fake.Frozen); Assert.Single(fake.Alerts.Where(a => a.Verdict == Verdict.Freeze));
    p.Kill(); }

[Fact] public void Event_for_a_process_that_started_later_is_ignored()   // Review Focus 3
{   var (engine, fake) = NewEngine();
    var eventTime = DateTime.UtcNow.AddSeconds(-10);
    using var p = TestHelper.Start("wait");
    engine.Handle(new DecoyOpened(p.Id, eventTime, @"C:\cebo", "cebo"), who: null);   // engine captures with notStartedAfter
    Assert.Empty(fake.Frozen);
    p.Kill(); }

[Fact] public void Freeze_includes_descendants()
{   var (engine, fake) = NewEngine();
    using var parent = TestHelper.Start("wait"); using var child = TestHelper.Start("wait");
    engine.Tree.Started(parent.Id, 1, DateTime.UtcNow.AddSeconds(-2)); engine.Tree.Started(child.Id, parent.Id, DateTime.UtcNow.AddSeconds(-1));
    engine.Handle(new DecoyOpened(parent.Id, DateTime.UtcNow, @"C:\cebo", "cebo"), ProcessIdentity.Capture(parent.Id));
    Assert.Equal(new[] { parent.Id, child.Id }.OrderBy(x => x), fake.Frozen.Single().OrderBy(x => x));
    parent.Kill(); child.Kill(); }

[Fact] public void Corrupt_config_and_state_are_reported_at_start()   // Review Focus 1-2
{   var (engine, fake) = NewEngine(configError: "JSON inválido", corruptState: true);
    engine.ReportStartupProblems();
    Assert.Equal(2, fake.Alerts.Count(a => a.Verdict == Verdict.AlertOnly)); }

[Fact] public void History_rotates_after_one_megabyte()
{   var dir = TempFiles.NewDir("hist"); var h = new History(dir);
    for (var i = 0; i < 6000; i++) h.Append(SampleAlert(new string('x', 200)));
    Assert.True(File.Exists(Path.Combine(dir, "history.1.jsonl")));
    Assert.True(new FileInfo(Path.Combine(dir, "history.jsonl")).Length <= 1_100_000); }
```
(`NewEngine` construye `FabxEngine` con `SafeDefault()` sin aprendizaje, `StateStore` temporal (con un `state.json` corrupto si `corruptState`), `EngineOptions.ConfigError = configError` y `FakeActions`, sin llamar a `Start`. `engine.Tree` y `engine.ReportStartupProblems()` son `internal` con `InternalsVisibleTo("FABX.Core.Tests")`. `RecordingActions` es un `IEngineActions` de los tests que registra y delega.)

- [ ] **Step 2: Escribir el test de integración (admin)**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Stealer_opening_a_decoy_is_frozen_before_it_reads()
{   Elevation.RequireAdmin();
    var profile = NewProfile("José Núñez", @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
    var config = FabxConfig.SafeDefault(); config.LearningDays = 0;
    config.Decoys.Add(new DecoySpec { Path = @"{AppData}\Exodus\exodus.wallet\seed.seco", Label = "cartera Exodus" });
    var fake = new RecordingActions(new DefaultEngineActions(new History(TempFiles.NewDir("h"))));
    using var engine = new FabxEngine(config, new StateStore(TempFiles.NewDir("s")), fake, Options(profile));
    engine.Start(); Thread.Sleep(800);
    var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
    var result = TempFiles.NewPath();
    using var p = TestHelper.Start("open", decoy, result);
    Thread.Sleep(2500);
    Assert.Contains(fake.Frozen, pids => pids.Contains(p.Id));
    Assert.False(File.Exists(result));   // frozen inside the open: never read a byte
    ProcessFreezer.Resume(p.Id); p.Kill(); }
```

- [ ] **Step 3: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~FabxEngine|FullyQualifiedName~History"` → FAIL.
- [ ] **Step 4: Implementar** `IEngineActions`, `DefaultEngineActions`, `History`, `FabxEngine`.
- [ ] **Step 5: Ejecutar** sin elevar → PASS (el de integración se verifica en Task 9).
- [ ] **Step 6: Commit** `feat(core): engine host, actions and history`.

---

### Task 9: Servicio de Windows y verificación elevada

**Files:**
- Create: `src/FABX.Service/FABX.Service.csproj` (Exe, referencia `System.ServiceProcess`), `src/FABX.Service/Program.cs`, `src/FABX.Service/FabxService.cs`, `src/FABX.Service/ServiceDirectories.cs`, `src/FABX.Service/config/fabx.json` (se copia a la salida), `tests/FABX.Service.Tests/` (xUnit, mismo patrón que Core.Tests)
- Test: `tests/FABX.Service.Tests/ServiceDirectoriesTests.cs` (`RequiresAdmin`), `tests/FABX.Service.Tests/ConsoleModeTests.cs` (`RequiresAdmin`), `tests/FABX.Core.Tests/ShippedConfigTests.cs` (sin admin)

**Interfaces:**
- Produces: `static string ServiceDirectories.EnsureStateDirectory(string path)` — crea la carpeta con DACL protegida: SYSTEM y Administradores control total, nadie más. Por defecto `%ProgramData%\FABX`.
- Produces: `FABX.Service.exe` — sin argumentos: `ServiceBase.Run(new FabxService())`; `--console [--config <ruta>] [--state <carpeta>]`: arranca el motor en primer plano, escribe la línea `FABX en marcha` en la salida estándar cuando está listo, y para con Enter o Ctrl+C. `FabxService.OnStart` carga config (`<exe>\config\fabx.json`), estado, perfiles reales y arranca `FabxEngine` con `DefaultEngineActions`; `OnStop` lo para. Los procesos congelados **siguen congelados** al parar.
- `config/fabx.json` inicial: cebos de carteras y navegadores que no estén en el PC (Exodus, Electrum, Atomic, Chromium falso, `{Desktop}\contraseñas.txt` oculto), archivos vigilados de Chrome, Edge, Brave, Firefox, Discord y Roblox con sus dueños (`Google LLC`/`chrome.exe`, `Microsoft Corporation`/`msedge.exe`, `Brave Software, Inc.`/`brave.exe`, `Mozilla Corporation`/`firefox.exe`, `Discord Inc.`/`Discord.exe`, `Roblox Corporation`/`RobloxPlayerBeta.exe`), `LogOnly` de Defender e indexador. (Plan 3 completa la lista y crea los cebos.)

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
// ShippedConfigTests (sin admin): la config que se distribuye carga sin errores y sus dueños coinciden con las apps instaladas.
[Fact] public void Shipped_config_loads_without_errors()
{   var r = ConfigLoader.Load(ShippedConfigPath()); Assert.Null(r.Error); Assert.NotEmpty(r.Config.GuardedFiles); }

[Fact] public void Owner_signers_match_installed_browsers()
{   var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
    foreach (var (exe, path) in new[] { ("chrome.exe", @"%ProgramFiles%\Google\Chrome\Application\chrome.exe"), ("msedge.exe", @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe") })
    {   var full = Environment.ExpandEnvironmentVariables(path); if (!File.Exists(full)) continue;
        var signer = FileSignature.Check(full).Signer;
        Assert.Contains(cfg.GuardedFiles.SelectMany(g => g.Owners), o => o.ExeName == exe && o.Signer == signer); } }

[Fact, Trait("Category","RequiresAdmin")]
public void State_directory_is_admin_only()
{   Elevation.RequireAdmin();
    var dir = ServiceDirectories.EnsureStateDirectory(TempFiles.NewPath("FABX"));
    var rules = new DirectoryInfo(dir).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
    Assert.All(rules, r => Assert.True(r.IdentityReference.Value is "S-1-5-18" or "S-1-5-32-544"));
    Assert.True(new DirectoryInfo(dir).GetAccessControl().AreAccessRulesProtected); }

[Fact, Trait("Category","RequiresAdmin")]
public void Console_mode_freezes_a_decoy_reader_and_stops_cleanly()
{   Elevation.RequireAdmin();
    // config temporal con un cebo en una carpeta temporal (perfil falso no aplica: usar ruta absoluta sin tokens)
    var decoy = TempFiles.NewFile(@"José Núñez\wallet.dat");
    var config = WriteConfig(decoy); var state = TempFiles.NewDir("state");
    using var service = StartServiceExe("--console", "--config", config, "--state", state);
    WaitForLine(service, "FABX en marcha", TimeSpan.FromSeconds(10));
    var result = TempFiles.NewPath();
    using var p = TestHelper.Start("open", decoy, result);
    Thread.Sleep(2500);
    Assert.False(File.Exists(result));                                     // frozen before reading
    Assert.Contains("wallet.dat", File.ReadAllText(Path.Combine(state, "history.jsonl")));
    service.StandardInput.WriteLine(); Assert.True(service.WaitForExit(5000));
    ProcessFreezer.Resume(p.Id); p.Kill(); }
```
(`PathPattern.Expand` acepta rutas absolutas sin tokens tal cual, así que el cebo de la prueba no necesita perfil.)

- [ ] **Step 2: Ejecutar** sin elevar `bash .superpowers/run-tests.sh` → FAIL los nuevos.
- [ ] **Step 3: Implementar** proyecto de servicio, `ServiceDirectories`, `config/fabx.json`.
- [ ] **Step 4: Ejecutar** sin elevar → PASS los no-admin.
- [ ] **Step 5: Pedir permiso al usuario y ejecutar elevado** (un aviso de UAC) todos los `Category=RequiresAdmin` de los dos proyectos de tests (Tasks 6, 8 y 9), con el mismo método del Plan 1 (`Start-Process powershell -Verb RunAs` con `-Command`, sin cambiar la política de ejecución), y leer los resultados.
- [ ] **Step 6: Commit** `feat(service): windows service host`; actualizar `CLAUDE.md` (cómo arrancar en modo consola) y `README.md` (estado del proyecto).

## Fuera de este plan (para no perderlo)

- **Plan 3 (capas):** crear y retirar cebos con inventario; firewall real para `QuarantineNetwork` (reglas por ejecutable, cortar conexiones abiertas); navegador lanzado de forma rara (`--remote-debugging-port`, oculto, padre sin firmar: necesita la línea de comandos del proceso); oplock sobre archivos reales con la app dueña cerrada; autocomprobación periódica (cebos que faltan, sesiones ETW caídas → reiniciarlas); lista completa de rutas.
- **Plan 4:** bandeja, pipe con verificación del cliente, confirmaciones con UAC para aprobar, historial visible, idiomas.
- **Plan 5:** instalador MSI (servicio con recuperación automática, desinstalación limpia), CI en GitHub Actions, primera versión.
