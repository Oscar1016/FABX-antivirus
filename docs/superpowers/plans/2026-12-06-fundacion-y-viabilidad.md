# FABX — Plan 1: Fundación y pruebas de viabilidad

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Dejar listo el proyecto y construir, con pruebas, las piezas de bajo nivel que el diseño necesita (identidad y firma de procesos, congelar, auditoría, oplocks, procesos nuevos), y medir con ellas las 4 pruebas de viabilidad del diseño §6.

**Architecture:** Una biblioteca `FABX.Core` (net481) con una clase por responsabilidad y P/Invoke propio; un ejecutable auxiliar de pruebas que hace de "otro proceso"; una consola `FABX.Spikes` que usa la biblioteca para medir latencias. El servicio, la bandeja, las tres capas completas y el instalador van en planes posteriores, escritos **después** de ver los resultados de este (el diseño dice que pueden cambiar partes).

**Tech Stack:** C# (LangVersion latest) sobre .NET Framework 4.8.1, SDK de .NET 10 fijado con `global.json`, xUnit 2, `Microsoft.Diagnostics.Tracing.TraceEvent`.

**Spec:** `docs/diseno.md`

## Global Constraints

- Target `net481`, x64, Windows 11 22H2+.
- Código del producto: **ninguna conexión de red**, ninguna dependencia salvo paquetes oficiales de Microsoft (`Microsoft.Diagnostics.Tracing.TraceEvent`). Tests: además `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`.
- Prohibido: ofuscar, empaquetar, inyectar en otros procesos, lanzar PowerShell, escribir claves `Run`, tocar Defender, descargar o ejecutar código.
- **Nunca tocar datos reales del usuario**: los tests y las mediciones solo usan archivos en carpetas temporales creadas por ellos mismos, y las borran al terminar. Cualquier cambio de sistema (directiva de auditoría) se restaura exactamente al valor anterior.
- Identificadores y comentarios de código en inglés; documentación en español.
- Compilación determinista: `<Deterministic>true</Deterministic>`, `<ContinuousIntegrationBuild>` a `true` cuando `$(CI)` es `true`, avisos como errores, metadatos completos (Company, Product, Description, Copyright, Version).
- Tests que necesitan administrador llevan `[Trait("Category", "RequiresAdmin")]` y fallan con el mensaje `"Run elevated: this test needs administrator rights"` si no hay elevación. Ejecución normal: `dotnet test --filter "Category!=RequiresAdmin"`.
- Commits locales por tarea solo con el visto bueno del usuario; nunca push.

## Review Focus

1. **El proceso ya no existe o el PID se reutiliza** cuando se va a identificar: `ProcessIdentity.Capture` devuelve `null`, nunca lanza. → test en Task 2.
2. **Congelar un proceso protegido o sin permisos** (System, Defender): `ProcessFreezer.Suspend` devuelve `false`, nunca lanza. → test en Task 3.
3. **Restaurar la directiva de auditoría** cuando el usuario ya la tenía activada (p. ej. éxito y error): se restaura exactamente. → test en Task 4.
4. **Retención con oplock que nunca cuelga al que abre**, aunque la decisión lance excepción o tarde: el lector termina dentro de `holdTimeout` + margen. → test en Task 6.
5. **Rutas con espacios y caracteres españoles** (usuario "José Núñez"): SACL, evento y comparación de rutas funcionan. → tests en Tasks 4 y 5.

---

## Estructura de archivos

```
FABX.sln
global.json                      SDK fijado
Directory.Build.props            ajustes comunes (target, determinista, metadatos)
LICENSE                          MIT
README.md                        borrador mínimo (es/en)
CLAUDE.md                        comandos de compilar y probar, reglas
.gitignore
src/FABX.Core/
  Native/NativeMethods.cs        todas las firmas P/Invoke y constantes
  Native/Privileges.cs           activar SeSecurityPrivilege / SeDebugPrivilege en el token
  Identity/SignatureInfo.cs      resultado de comprobar firma
  Identity/FileSignature.cs      firma Authenticode embebida o de catálogo
  Identity/ProcessIdentity.cs    captura de ruta, hash, firma, padre de un PID
  Freezing/ProcessFreezer.cs     congelar / reanudar
  Auditing/AuditPolicy.cs        leer / cambiar la subcategoría "Sistema de archivos"
  Auditing/FileAuditRule.cs      añadir / quitar / consultar SACL de lectura
  Auditing/FileAccessWatcher.cs  suscripción a 4656/4663
  Oplocks/OplockGuard.cs         retención con oplock
  Processes/ProcessStartWatcher.cs  procesos nuevos por ETW
src/FABX.Spikes/Program.cs       mediciones de viabilidad
tests/FABX.TestHelper/Program.cs ejecutable auxiliar ("otro proceso")
tests/FABX.Core.Tests/...        un archivo de tests por clase
docs/viabilidad.md               resultados y conclusiones
```

---

### Task 1: Preparación y esqueleto

**Files:**
- Create: `global.json`, `Directory.Build.props`, `FABX.sln`, `src/FABX.Core/FABX.Core.csproj`, `tests/FABX.Core.Tests/FABX.Core.Tests.csproj`, `tests/FABX.TestHelper/FABX.TestHelper.csproj`, `tests/FABX.TestHelper/Program.cs`, `LICENSE`, `README.md`, `CLAUDE.md`, `.gitignore`
- Test: `tests/FABX.Core.Tests/TestHelperTests.cs`

**Interfaces:**
- Produces: `tests/FABX.TestHelper` (exe) con modos:
  - `tick <file>`: añade una línea con un contador al archivo cada 10 ms, sin fin.
  - `open <path> <resultFile>`: escribe en `resultFile` la hora UTC en ticks antes de abrir `path` para leer (compartiendo lectura/escritura/borrado), lee 1 byte, escribe la hora después de abrir, y sale con código 0 (o 2 si falla la apertura).
  - `wait`: espera indefinidamente (para tests de congelar e identidad).
- Produces: `TestHelper.Path` (static string, en el proyecto de tests) con la ruta al exe auxiliar compilado; `TestHelper.Start(params string[] args) -> Process`.
- Produces: `Elevation.IsElevated() -> bool` y `Elevation.RequireAdmin()` (lanza con el mensaje de Global Constraints) en el proyecto de tests.
- Produces: `TempFiles.NewPath(string? relative = null) -> string` (ruta nueva, sin crear, bajo una carpeta temporal propia `%TEMP%\fabx-tests-<guid>`; `relative` puede incluir subcarpetas, que se crean) y `TempFiles.NewFile(string relative, string content = "fake") -> string` (igual, pero crea el archivo). La carpeta se borra al acabar la ejecución de tests.

- [ ] **Step 1: Instalar el SDK de .NET 10** — pedir permiso al usuario antes (descarga oficial de Microsoft, unos 250 MB): `winget install --id Microsoft.DotNet.SDK.10 -e`. Verificar: `dotnet --list-sdks` muestra una línea `10.0.x`.
- [ ] **Step 2: `git init`** en la raíz del proyecto, crear `.gitignore` (bin/, obj/, *.user, .vs/, TestResults/), `LICENSE` MIT (año 2026, titular "Xia and FABX contributors").
- [ ] **Step 3: Crear `global.json`** con `"sdk": { "version": "10.0.100", "rollForward": "latestFeature" }` y `Directory.Build.props` según Global Constraints (Company "Xia and FABX contributors", Product "FABX", Version 0.1.0).
- [ ] **Step 4: Crear solución y proyectos**: `FABX.Core` (classlib net481), `FABX.TestHelper` (exe net481), `FABX.Core.Tests` (xUnit, net481, referencia a Core y a TestHelper con `ReferenceOutputAssembly=false` para que el exe se copie junto a los tests).
- [ ] **Step 5: Escribir el test que falla**

```csharp
[Fact]
public void TestHelper_tick_writes_increasing_counter()
{
    var file = TempFiles.NewPath();
    using var p = TestHelper.Start("tick", file);
    Thread.Sleep(200);
    p.Kill();
    var lines = File.ReadAllLines(file);
    Assert.True(lines.Length >= 5);
    Assert.Equal(lines.Select(int.Parse), lines.Select(int.Parse).OrderBy(x => x));
}
```

- [ ] **Step 6: Ejecutar** `dotnet test --filter "Category!=RequiresAdmin"` → FAIL (TestHelper no implementado).
- [ ] **Step 7: Implementar los modos de `FABX.TestHelper`** según Interfaces.
- [ ] **Step 8: Ejecutar** el mismo comando → PASS.
- [ ] **Step 9: Escribir `CLAUDE.md`** con: comandos `dotnet build -c Release`, `dotnet test --filter "Category!=RequiresAdmin"`, cómo correr los tests de admin (ver Task 8), las reglas de Global Constraints, y que el diseño está en `docs/diseno.md`. `README.md`: dos párrafos (es/en) "en construcción, no usar todavía".
- [ ] **Step 10: Commit** (si el usuario lo aprobó) `chore: project skeleton`.

---

### Task 2: Identidad de procesos y firmas

**Files:**
- Create: `src/FABX.Core/Native/NativeMethods.cs`, `src/FABX.Core/Identity/SignatureInfo.cs`, `src/FABX.Core/Identity/FileSignature.cs`, `src/FABX.Core/Identity/ProcessIdentity.cs`
- Test: `tests/FABX.Core.Tests/FileSignatureTests.cs`, `tests/FABX.Core.Tests/ProcessIdentityTests.cs`

**Interfaces:**
- Produces: `public sealed record SignatureInfo(SignatureState State, string? Signer)`; `public enum SignatureState { Unsigned, Valid, Invalid }`. `Signer` = CN del sujeto del certificado firmante (p. ej. `"Microsoft Windows"`, `"Google LLC"`).
- Produces: `public static SignatureInfo FileSignature.Check(string path)` — prueba firma embebida (`WinVerifyTrust`, WINTRUST_ACTION_GENERIC_VERIFY_V2, sin revocación en línea: `WTD_REVOKE_NONE` + `WTD_CACHE_ONLY_URL_RETRIEVAL`, para no conectarse a internet) y, si no hay, firma de catálogo (`CryptCATAdminAcquireContext2` / `CryptCATAdminCalcHashFromFileHandle2` / `CryptCATAdminEnumCatalogFromHash`). Nunca lanza por un archivo sin firma; archivo inexistente → `Unsigned`.
- Produces: `public sealed record ProcessIdentity(int Pid, int ParentPid, string ImagePath, string Sha256, SignatureInfo Signature, DateTime StartTimeUtc)` y `public static ProcessIdentity? ProcessIdentity.Capture(int pid)` — ruta con `QueryFullProcessImageName` (PROCESS_QUERY_LIMITED_INFORMATION), padre por `NtQueryInformationProcess` o snapshot, hora de inicio con `GetProcessTimes`. Devuelve `null` si el proceso no existe o no se puede abrir.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Catalog_signed_system_binary_is_valid_microsoft()
{   var s = FileSignature.Check(Environment.ExpandEnvironmentVariables(@"%WINDIR%\System32\cmd.exe"));
    Assert.Equal(SignatureState.Valid, s.State);
    Assert.Equal("Microsoft Windows", s.Signer); }

[Fact] public void Own_unsigned_build_is_unsigned()
{   Assert.Equal(SignatureState.Unsigned, FileSignature.Check(TestHelper.Path).State); }

[Fact] public void Tampered_signed_file_is_invalid()
{   // copia %ProgramFiles%\dotnet\dotnet.exe (firma embebida) a temp e invierte el byte en el offset 0x400 (dentro de la primera sección, fuera de la firma)
    Assert.Equal(SignatureState.Invalid, FileSignature.Check(tamperedCopy).State); }

[Fact] public void Missing_file_is_unsigned()
{   Assert.Equal(SignatureState.Unsigned, FileSignature.Check(@"C:\no\existe.exe").State); }

[Fact] public void Capture_running_helper()
{   using var p = TestHelper.Start("wait");
    var id = ProcessIdentity.Capture(p.Id)!;
    Assert.Equal(TestHelper.Path, id.ImagePath, StringComparer.OrdinalIgnoreCase);
    Assert.Equal(Process.GetCurrentProcess().Id, id.ParentPid);
    Assert.Equal(Sha256Of(TestHelper.Path), id.Sha256);
    Assert.Equal(SignatureState.Unsigned, id.Signature.State); }

[Fact] public void Capture_exited_process_returns_null()   // Review Focus 1
{   var p = TestHelper.Start("wait"); var pid = p.Id; p.Kill(); p.WaitForExit();
    Assert.Null(ProcessIdentity.Capture(pid)); }
```

- [ ] **Step 2: Ejecutar** `dotnet test --filter "FullyQualifiedName~Signature|FullyQualifiedName~ProcessIdentity"` → FAIL (tipos no existen).
- [ ] **Step 3: Implementar** `NativeMethods` (solo lo necesario), `SignatureInfo`, `FileSignature.Check`, `ProcessIdentity.Capture`. Hash SHA-256 en mayúsculas hexadecimales, leyendo el archivo con lectura compartida.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): process identity and signature checks`.

---

### Task 3: Congelar y reanudar

**Files:**
- Create: `src/FABX.Core/Freezing/ProcessFreezer.cs`, `src/FABX.Core/Native/Privileges.cs`
- Test: `tests/FABX.Core.Tests/ProcessFreezerTests.cs`

**Interfaces:**
- Consumes: `NativeMethods` (Task 2).
- Produces: `public static bool ProcessFreezer.Suspend(int pid)` y `public static bool ProcessFreezer.Resume(int pid)` con `NtSuspendProcess`/`NtResumeProcess` (acceso PROCESS_SUSPEND_RESUME). Devuelven `false` si no se puede (sin permisos, proceso protegido, no existe); nunca lanzan.
- Produces: `public static bool Privileges.Enable(string privilegeName)` (p. ej. `"SeDebugPrivilege"`, `"SeSecurityPrivilege"`) sobre el token del proceso actual; `false` si el token no lo tiene.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Suspended_helper_stops_ticking_and_resumes()
{   var file = TempFiles.NewPath(); using var p = TestHelper.Start("tick", file);
    Thread.Sleep(150);
    Assert.True(ProcessFreezer.Suspend(p.Id));
    var frozenCount = File.ReadAllLines(file).Length; Thread.Sleep(300);
    Assert.Equal(frozenCount, File.ReadAllLines(file).Length);
    Assert.True(ProcessFreezer.Resume(p.Id)); Thread.Sleep(150);
    Assert.True(File.ReadAllLines(file).Length > frozenCount);
    p.Kill(); }

[Fact] public void Suspend_system_process_returns_false()   // Review Focus 2
{   Assert.False(ProcessFreezer.Suspend(4)); }

[Fact] public void Suspend_missing_pid_returns_false()
{   Assert.False(ProcessFreezer.Suspend(FindUnusedPid())); }
```

- [ ] **Step 2: Ejecutar** `dotnet test --filter "FullyQualifiedName~ProcessFreezer"` → FAIL.
- [ ] **Step 3: Implementar** `ProcessFreezer` y `Privileges`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): suspend and resume processes`.

---

### Task 4: Directiva de auditoría y SACL de lectura

**Files:**
- Create: `src/FABX.Core/Auditing/AuditPolicy.cs`, `src/FABX.Core/Auditing/FileAuditRule.cs`
- Test: `tests/FABX.Core.Tests/AuditPolicyTests.cs`, `tests/FABX.Core.Tests/FileAuditRuleTests.cs` (todos `RequiresAdmin`)

**Interfaces:**
- Consumes: `Privileges.Enable("SeSecurityPrivilege")` (Task 3).
- Produces: `[Flags] public enum AuditSetting { None = 0, Success = 1, Failure = 2 }`; `public static AuditSetting AuditPolicy.GetFileSystem()` y `public static void AuditPolicy.SetFileSystem(AuditSetting value)` con `AuditQuerySystemPolicy`/`AuditSetSystemPolicy` sobre la subcategoría `0CCE921D-69AE-11D9-BED3-505054503030`. Para dejarla vacía se usa `POLICY_AUDIT_EVENT_NONE` (4).
- Produces: `public static void FileAuditRule.AddReadAudit(string path)`, `RemoveReadAudit(string path)`, `bool HasReadAudit(string path)` — regla de auditoría de éxito para `Everyone` con `FileSystemRights.ReadData` (sin herencia para archivos), vía `FileSecurity` con `AccessControlSections.Audit`. Solo toca la regla propia: otras reglas existentes se conservan.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Set_and_restore_file_system_audit_exactly()   // Review Focus 3
{   Elevation.RequireAdmin();
    var original = AuditPolicy.GetFileSystem();
    try {
        foreach (var v in new[]{ AuditSetting.Success, AuditSetting.Success|AuditSetting.Failure, AuditSetting.None }) {
            AuditPolicy.SetFileSystem(v); Assert.Equal(v, AuditPolicy.GetFileSystem()); }
    } finally { AuditPolicy.SetFileSystem(original); }
    Assert.Equal(original, AuditPolicy.GetFileSystem()); }

[Fact, Trait("Category","RequiresAdmin")]
public void Read_audit_rule_roundtrip_keeps_other_rules()
{   Elevation.RequireAdmin();
    var f = TempFiles.NewFile(@"José Núñez\carpeta con espacios\contraseñas.txt");   // Review Focus 5
    AddUnrelatedAuditRule(f);   // regla de escritura para "Users"
    FileAuditRule.AddReadAudit(f); Assert.True(FileAuditRule.HasReadAudit(f));
    FileAuditRule.RemoveReadAudit(f); Assert.False(FileAuditRule.HasReadAudit(f));
    Assert.True(HasUnrelatedAuditRule(f)); }
```

- [ ] **Step 2: Ejecutar elevado** (ver Task 8, Step 1, para cómo) `dotnet test --filter "FullyQualifiedName~Audit"` → FAIL.
- [ ] **Step 3: Implementar** `AuditPolicy` y `FileAuditRule`.
- [ ] **Step 4: Ejecutar elevado** → PASS. Ejecutar sin elevar → los dos fallan con el mensaje de Global Constraints.
- [ ] **Step 5: Commit** `feat(core): audit policy and read-audit SACLs`.

---

### Task 5: Vigilante del registro de seguridad

**Files:**
- Create: `src/FABX.Core/Auditing/FileAccessWatcher.cs`
- Test: `tests/FABX.Core.Tests/FileAccessWatcherTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Consumes: `AuditPolicy`, `FileAuditRule` (Task 4).
- Produces: `public sealed record FileAccessEvent(int EventId, string ObjectPath, int Pid, string ProcessName, uint AccessMask, DateTime LoggedUtc, DateTime ReceivedUtc)`.
- Produces: `public sealed class FileAccessWatcher : IDisposable` con `FileAccessWatcher(IEnumerable<string> watchedPaths)`, `event Action<FileAccessEvent> FileAccessed`, `void Start()`, `void SetWatchedPaths(IEnumerable<string> paths)`. Usa `EventLogWatcher` sobre `Security` con XPath para EventID 4656 y 4663 (`*[System[(EventID=4656 or EventID=4663)]]`), filtra en código por `ObjectName` comparando rutas sin distinguir mayúsculas. `ProcessId` llega en hexadecimal (`0x1A2C`): convertir. Solo emite eventos de rutas vigiladas.

- [ ] **Step 1: Escribir el test que falla**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Reports_helper_reading_audited_file_with_its_pid()
{   Elevation.RequireAdmin();
    var original = AuditPolicy.GetFileSystem();
    var f = TempFiles.NewFile(@"José Núñez\Login Data");   // Review Focus 5
    try {
        AuditPolicy.SetFileSystem(original | AuditSetting.Success);
        FileAuditRule.AddReadAudit(f);
        var got = new BlockingCollection<FileAccessEvent>();
        using var w = new FileAccessWatcher(new[]{ f }); w.FileAccessed += got.Add; w.Start();
        using var p = TestHelper.Start("open", f, TempFiles.NewPath()); p.WaitForExit();
        Assert.True(got.TryTake(out var e, TimeSpan.FromSeconds(3)));
        Assert.Equal(p.Id, e.Pid);
        Assert.Equal(f, e.ObjectPath, StringComparer.OrdinalIgnoreCase);
        Assert.EndsWith("FABX.TestHelper.exe", e.ProcessName, StringComparison.OrdinalIgnoreCase);
    } finally { FileAuditRule.RemoveReadAudit(f); AuditPolicy.SetFileSystem(original); } }
```

- [ ] **Step 2: Ejecutar elevado** `dotnet test --filter "FullyQualifiedName~FileAccessWatcher"` → FAIL.
- [ ] **Step 3: Implementar** `FileAccessWatcher`.
- [ ] **Step 4: Ejecutar elevado** → PASS.
- [ ] **Step 5: Commit** `feat(core): security log file-access watcher`.

---

### Task 6: Retención con oplock

**Files:**
- Create: `src/FABX.Core/Oplocks/OplockGuard.cs`
- Test: `tests/FABX.Core.Tests/OplockGuardTests.cs` (no necesita admin)

**Interfaces:**
- Produces: `public sealed class OplockGuard : IDisposable` con `OplockGuard(string path, TimeSpan holdTimeout, Func<string, CancellationToken, Task> onBreak)`, `void Arm()`, `bool IsArmed { get; }`. Abre el archivo con `FILE_FLAG_OVERLAPPED` y compartición total, pide oplock `READ|HANDLE|WRITE` con `FSCTL_REQUEST_OPLOCK` (`0x00090240`, `REQUEST_OPLOCK_INPUT_FLAG_REQUEST`). Cuando se rompe: llama a `onBreak(path, token)` y espera como mucho `holdTimeout` (token cancelado al vencer); después, **pase lo que pase** (terminó, lanzó o venció), reconoce cerrando el handle y vuelve a armarse. Si el archivo desaparece, `IsArmed` = `false` sin lanzar.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public async Task Reader_is_held_until_decision_completes()
{   var f = TempFiles.NewFile("cebo.txt");
    var breakAt = new TaskCompletionSource<DateTime>();
    using var g = new OplockGuard(f, TimeSpan.FromSeconds(2), async (_, ct) => { breakAt.TrySetResult(DateTime.UtcNow); await Task.Delay(500, ct); });
    g.Arm();
    var result = TempFiles.NewPath();
    using var p = TestHelper.Start("open", f, result); p.WaitForExit(5000);
    var (before, after) = ReadOpenTimes(result);
    var brk = await breakAt.Task;
    Assert.True(after - brk >= TimeSpan.FromMilliseconds(450));   // la apertura esperó a la decisión
    Assert.True(g.IsArmed); }   // se rearma

[Fact] public void Reader_is_released_when_decision_throws()   // Review Focus 4
{   var f = TempFiles.NewFile("cebo.txt");
    using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, __) => throw new InvalidOperationException());
    g.Arm();
    using var p = TestHelper.Start("open", f, TempFiles.NewPath());
    Assert.True(p.WaitForExit(1500)); Assert.Equal(0, p.ExitCode); }

[Fact] public void Reader_is_released_when_decision_hangs()   // Review Focus 4
{   var f = TempFiles.NewFile("cebo.txt");
    using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, __) => new TaskCompletionSource<bool>().Task);
    g.Arm();
    using var p = TestHelper.Start("open", f, TempFiles.NewPath());
    Assert.True(p.WaitForExit(1500)); }

[Fact] public void Deleted_file_disarms_without_throwing()
{   var f = TempFiles.NewFile("cebo.txt");
    using var g = new OplockGuard(f, TimeSpan.FromMilliseconds(300), (_, __) => Task.CompletedTask); g.Arm();
    File.Delete(f); Thread.Sleep(300);
    Assert.False(g.IsArmed); }
```

- [ ] **Step 2: Ejecutar** `dotnet test --filter "FullyQualifiedName~OplockGuard"` → FAIL.
- [ ] **Step 3: Implementar** `OplockGuard`. Si el primer test demuestra que una apertura de solo lectura **no** queda retenida, no forzarlo: anotar el comportamiento observado en `docs/viabilidad.md` (Task 8) y marcar ese test con `Skip = "ver docs/viabilidad.md"`; los de Review Focus 4 deben pasar igualmente.
- [ ] **Step 4: Ejecutar** → PASS (o el resultado documentado del Step 3).
- [ ] **Step 5: Commit** `feat(core): oplock hold guard`.

---

### Task 7: Vigilante de procesos nuevos (ETW)

**Files:**
- Create: `src/FABX.Core/Processes/ProcessStartWatcher.cs`
- Modify: `src/FABX.Core/FABX.Core.csproj` (paquete `Microsoft.Diagnostics.Tracing.TraceEvent`, última estable)
- Test: `tests/FABX.Core.Tests/ProcessStartWatcherTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Produces: `public sealed record ProcessStartEvent(int Pid, int ParentPid, string ImageFileName, DateTime StartedUtc, DateTime ReceivedUtc)`.
- Produces: `public sealed class ProcessStartWatcher : IDisposable` con `event Action<ProcessStartEvent> ProcessStarted`, `void Start()`. Sesión ETW en tiempo real de nombre `"FABX-ProcessStart"` con el proveedor `Microsoft-Windows-Kernel-Process` (palabra clave de procesos), el temporizador de vaciado más bajo que permita Windows, y limpieza de una sesión huérfana con ese nombre al arrancar.

- [ ] **Step 1: Escribir el test que falla**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Reports_new_helper_process_quickly()
{   Elevation.RequireAdmin();
    var got = new BlockingCollection<ProcessStartEvent>();
    using var w = new ProcessStartWatcher(); w.ProcessStarted += got.Add; w.Start();
    Thread.Sleep(500);   // sesión lista
    using var p = TestHelper.Start("wait");
    ProcessStartEvent? e = null;
    var deadline = DateTime.UtcNow.AddSeconds(3);
    while (DateTime.UtcNow < deadline && got.TryTake(out var x, 200)) if (x.Pid == p.Id) { e = x; break; }
    p.Kill();
    Assert.NotNull(e);
    Assert.Equal(Process.GetCurrentProcess().Id, e!.ParentPid);
    Assert.EndsWith("FABX.TestHelper.exe", e.ImageFileName, StringComparison.OrdinalIgnoreCase); }
```

- [ ] **Step 2: Ejecutar elevado** `dotnet test --filter "FullyQualifiedName~ProcessStartWatcher"` → FAIL.
- [ ] **Step 3: Implementar** `ProcessStartWatcher`.
- [ ] **Step 4: Ejecutar elevado** → PASS.
- [ ] **Step 5: Commit** `feat(core): ETW process start watcher`.

---

### Task 8: Pruebas de viabilidad y conclusiones

**Files:**
- Create: `src/FABX.Spikes/FABX.Spikes.csproj`, `src/FABX.Spikes/Program.cs`, `docs/viabilidad.md`

**Interfaces:**
- Consumes: todo lo anterior y `FABX.TestHelper`.
- Produces: `FABX.Spikes.exe <medición>` con:
  - `audit-latency`: 30 veces, el auxiliar abre un archivo auditado; mide `ReceivedUtc` − hora de apertura escrita por el auxiliar. Imprime p50, p95 y máximo en ms.
  - `oplock-identify`: 30 veces, con `OplockGuard` armado y auditoría activa sobre el mismo archivo; dentro de `onBreak`, espera hasta 500 ms a que `FileAccessWatcher` entregue el evento del lector, y si llega, congela su PID con `ProcessFreezer` **antes** de soltar el oplock. Imprime: % de veces identificado antes de soltar, latencia p50/p95, y si el auxiliar llegó a leer el byte antes de congelarse.
  - `etw-latency`: 30 procesos auxiliares; mide `ReceivedUtc` − `StartedUtc` y − hora de `Process.Start`. p50/p95/máx.
  - Todas restauran la directiva de auditoría y borran sus archivos al terminar, también si se interrumpen (Ctrl+C).

- [ ] **Step 1: Pedir permiso al usuario** para ejecutar elevado (aviso de UAC que acepta él) los tests `RequiresAdmin` y las mediciones. Explicar que la auditoría de "Sistema de archivos" se activa durante la prueba y se restaura después. Forma de ejecutarlo: `Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile','-Command','cd <repo>; dotnet test --filter Category=RequiresAdmin *> TestResults\admin.log; .\src\FABX.Spikes\bin\Release\net481\FABX.Spikes.exe audit-latency *> TestResults\spikes.log; ...'` y leer los logs después.
- [ ] **Step 2: Implementar `FABX.Spikes`** con las tres mediciones.
- [ ] **Step 3: Ejecutar** las mediciones elevadas (Step 1) y guardar las salidas.
- [ ] **Step 4: Prueba manual de perfil falso en Chrome y Edge, sin tocar los perfiles reales:** lanzar cada navegador con `--user-data-dir=<carpeta temporal nueva>`, cerrarlo, crear en esa carpeta un perfil falso con nombre fuera de los patrones (`Default`, `Profile N`, `Guest Profile`, `System Profile`), p. ej. `Account Data`, con un `Login Data` falso; abrir de nuevo el navegador con ese `--user-data-dir`, revisar el selector de perfiles y `chrome://version`/`edge://version`, cerrarlo y comprobar si la carpeta falsa sigue intacta (hash). Repetir creando y cambiando de perfil. Borrar la carpeta temporal al final.
- [ ] **Step 5: Escribir `docs/viabilidad.md`**: tabla con cada medición (p50/p95/máx, % identificado antes de leer), resultado de Chrome/Edge, y para cada uno la conclusión sobre el diseño: qué se confirma, qué cambia (p. ej. "la retención con oplock no sirve para lectores de solo lectura → capa 1 queda en congelar al recibir el evento"). Usar `haiku-repetitivo` si conviene para dar formato a las tablas.
- [ ] **Step 6: Commit** `docs: feasibility results`.
- [ ] **Step 7: Presentar los resultados al usuario** y, con ellos, actualizar `docs/diseno.md` donde haga falta antes de escribir el Plan 2 (servicio + capas).

---

## Planes siguientes (se escriben después de este)

- **Plan 2:** servicio de Windows, estado persistente, configuración JSON y motor de decisión (qué se congela, permitidos, dueños).
- **Plan 3:** capas 1, 2 y 3 sobre el servicio, con el ladrón falso completo.
- **Plan 4:** app de bandeja, avisos, confirmaciones con UAC, historial, idiomas.
- **Plan 5:** instalador MSI, autocomprobación, desinstalación limpia, CI en GitHub Actions, primera versión publicada.
