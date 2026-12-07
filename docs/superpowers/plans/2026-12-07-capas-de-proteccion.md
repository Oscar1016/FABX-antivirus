# FABX — Plan 3: Las tres capas de verdad

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Que las tres capas protejan en un PC real. FABX planta sus cebos y los retira sin tocar nada ajeno. Deja sin internet, con el firewall de Windows, a los programas en cuarentena y corta sus conexiones. Congela los navegadores lanzados para robar cookies y retiene los archivos reales mientras su aplicación está cerrada. Se autocomprueba cada pocos minutos, y un ladrón falso inofensivo lo demuestra de punta a punta.

**Architecture:** Dos piezas nuevas en `FABX.Core`:
- `Decoys/`: contenido de los cebos, y plantarlos y retirarlos con inventario, a prueba de junctions.
- `Network/`: reglas del firewall de Windows por COM (`HNetCfg.FwPolicy2`) y corte de conexiones TCP IPv4.

`FabxEngine` las usa:
- planta los cebos al arrancar y en la autocomprobación, y los retira cuando aparece la aplicación real;
- congela al programa mientras le pone la cuarentena;
- decide sobre los navegadores mirando su línea de órdenes;
- retiene con oplock los archivos reales cuyo dueño no está abierto.

`FABX.FakeStealer` es un ejecutable aparte que se distribuye para probar la instalación.

**Tech Stack:** el del Plan 2, más:
- COM del firewall de Windows, con `dynamic` y la referencia `Microsoft.CSharp` del propio .NET Framework;
- `iphlpapi` (`GetExtendedTcpTable`/`SetTcpEntry`);
- `NtQueryInformationProcess` clase 60 (línea de órdenes).

**Spec:** `docs/diseno.md` (§5.1–5.4, §5.7) y `docs/viabilidad.md`. Plan anterior: `docs/superpowers/plans/2026-12-06-servicio-y-motor.md` (su sección "Fuera de este plan" define este).

## Global Constraints

- Siguen vigentes las de los Planes 1 y 2:
  - net481 x64; sin red; sin ofuscar, inyectar, PowerShell, claves `Run` ni tocar Defender;
  - nunca datos reales del usuario en los tests;
  - código en inglés y documentación en español;
  - tests de administrador con `Category=RequiresAdmin`;
  - ninguna lista de rutas dentro del ejecutable.
- **Regla de oro de los cebos:**
  - Se crean solo donde no existe ni la carpeta de la aplicación (`root`) ni ninguna marca de que la aplicación real está instalada (`realAppMarkers`).
  - Nunca se sobrescribe ni se modifica un archivo existente.
  - Nunca se sigue un junction ni un enlace simbólico.
  - Solo se borra lo que el inventario dice que creó FABX y sigue igual (mismo SHA-256).
- **Contenido de los cebos:**
  - formato plausible, nunca datos válidos;
  - aleatorio en cada archivo;
  - las plantillas de texto viven en el JSON, no en el ejecutable.
- **Firewall:**
  - FABX solo crea, cambia o borra reglas de su propio grupo: `FABX`. Los tests usan `FABX-Test-<guid>` y lo borran siempre.
  - Nunca enciende ni apaga el firewall.
  - Nunca toca reglas ajenas.
- **Conexiones:** los únicos intentos de conexión del repositorio son del ladrón falso y del `connect` del ayudante de tests, siempre a `192.0.2.1` (TEST-NET-1, no lleva a ningún sitio). Además, los tests usan conexiones locales a `127.0.0.1`.
- **Aprendizaje:**
  - Lo nuevo de las capas 1 y 2 (cebos, navegador con depuración, archivos reales retenidos) respeta el aprendizaje y `FreezingEnabled`.
  - Lo de la capa 3 no: la cuarentena y los hijos de un programa en cuarentena, incluido el navegador.
- **Ronda de administrador:**
  - Se ejecuta un proyecto de tests detrás del otro (Core, luego Service), no en paralelo.
  - Cada test elevado congela solo sus propios procesos (`RecordingActions`) o descongela todo lo que quedó en `Pending`.
  - Cada test borra su grupo de reglas del firewall.

## Review Focus

1. **El usuario instala más tarde la aplicación real** (Exodus) donde FABX puso un cebo. El cebo se retira antes de que la aplicación lo use, y la aplicación nunca se congela por abrir su propia carpeta. Tests en Tasks 5 y 6.
2. **Un junction o enlace en el perfil** puesto por un programa sin privilegios para que FABX (SYSTEM) cree archivos en otra carpeta. No se crea nada fuera. Test en Task 2.
3. **El firewall de Windows está apagado** o lo controla otro antivirus. FABX lo dice en el historial y no presume de proteger. Test en Task 4.
4. **Un programa en cuarentena que conecta en sus primeros milisegundos.** Está congelado mientras se crea la regla. Test en Task 5.
5. **Un perfil donde FABX no puede escribir**, o varios perfiles. Se salta, se anota, los demás reciben sus cebos y nunca se cae. Test en Task 2.

---

## Estructura de archivos

```
src/FABX.Core/
  Config/FabxConfig.cs, ConfigLoader.cs, PathPattern.cs   (modificar) campos nuevos y {ProgramFiles}
  Decoys/DecoyContent.cs        bytes de cada cebo (sqlite / text / binary)
  Decoys/DecoyPlanter.cs        plantar, retirar, detectar la aplicación real
  Network/INetworkQuarantine.cs interfaz de la cuarentena de red
  Network/WindowsFirewallQuarantine.cs  reglas del firewall de Windows por COM
  Network/TcpConnections.cs     cortar conexiones TCP IPv4 de un proceso
  Engine/RealFileGuards.cs      oplocks sobre archivos reales con el dueño cerrado
  Engine/*.cs, Identity/ProcessIdentity.cs, Rules/ProcessRules.cs, State/FabxState.cs, Watching/*, Processes/* (modificar)
src/FABX.FakeStealer/           ladrón falso que se distribuye
src/FABX.Service/               --retire-decoys, --firewall-group, firewall real, config completa
tests/FABX.TestHelper/          + connect, hold
tests/...                       un archivo de tests por clase nueva
```

---

### Task 1: Configuración ampliada y contenido de los cebos

**Files:**
- Modify: `src/FABX.Core/Config/FabxConfig.cs`, `src/FABX.Core/Config/ConfigLoader.cs`, `src/FABX.Core/Config/PathPattern.cs`
- Create: `src/FABX.Core/Decoys/DecoyContent.cs`
- Test: `tests/FABX.Core.Tests/DecoyContentTests.cs`; añadir a `ConfigLoaderTests.cs` y `PathPatternTests.cs`

**Interfaces:**
- Produces, `DecoySpec` gana estos campos (listas creadas al leer, como las demás):

  | Campo | JSON | Qué es |
  |---|---|---|
  | `string Root` | `root` | Carpeta más alta que FABX crea. `""` = la carpeta del cebo ya debe existir; FABX solo crea el archivo. |
  | `List<string> RealAppMarkers` | `realAppMarkers` | Rutas cuya existencia indica que la aplicación real está instalada. |
  | `List<OwnerSpec> Owners` | `owners` | La aplicación real, si la hay. |
  | `string Content` | `content` | `sqlite`, `text` o `binary`. |
  | `string Text` | `text` | Plantilla de `text`: cada `{rand}` son 12 letras o dígitos aleatorios. |
  | `int Size` | `size` | Bytes de `binary`. |

- Produces, `FabxConfig` gana:

  | Campo | JSON | Por defecto |
  |---|---|---|
  | `List<string> Browsers` | `browsers` | — |
  | `List<string> BrowserDebugFlags` | `browserDebugFlags` | — |
  | `int SelfCheckMinutes` | `selfCheckMinutes` | 5 |
  | `bool HoldRealFiles` | `holdRealFiles` | `true` (se pone también en `[OnDeserializing]`, como `LearningDays`) |

  `SafeDefault()` rellena las dos listas (no son rutas, como `ScriptHosts`):
  - `Browsers` = `chrome.exe`, `msedge.exe`, `brave.exe`, `opera.exe`, `vivaldi.exe`, `firefox.exe`.
  - `BrowserDebugFlags` = `--remote-debugging-port`, `--remote-debugging-pipe`, `--headless`, `-headless`, `--marionette`, `-marionette`.
- `ConfigLoader` corrige los valores malos:
  - `Content` desconocido → `binary`;
  - `Size` fuera de 16–1 048 576 → 2048;
  - `SelfCheckMinutes` fuera de 1–60 → 5;
  - `Browsers` o `BrowserDebugFlags` vacías → las de `SafeDefault()`.
- `PathPattern`: tokens nuevos `{ProgramFiles}` y `{ProgramFilesX86}` (`Environment.SpecialFolder`, iguales para todos los perfiles).
- Produces: `static byte[] DecoyContent.Create(DecoySpec spec)`. Aleatoriedad con `RandomNumberGenerator`.
  - `binary`: `Size` bytes aleatorios.
  - `text`: UTF-8 sin BOM.
  - `sqlite`: base de datos SQLite 3 **válida y vacía**, de una página de 4096 bytes. Valores en big-endian:

    | Posición | Valor |
    |---|---|
    | 0–15 | `"SQLite format 3\0"` |
    | 16–17 | `0x10 0x00` |
    | 18–19 | `1`, `1` |
    | 21–23 | `64`, `32`, `32` |
    | 24–27 | `1` |
    | 28–31 | `1` |
    | 44–47 | `4` |
    | 56–59 | `1` |
    | 92–95 | `1` |
    | 96–99 | `3046000` |
    | 100–107 | `0x0D`, `0x00 0x00`, `0x00 0x00`, `0x10 0x00`, `0x00` |

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Sqlite_decoy_is_a_valid_empty_database()
{   var b = DecoyContent.Create(new DecoySpec { Content = "sqlite" });
    Assert.Equal(4096, b.Length);
    Assert.Equal("SQLite format 3\0", Encoding.ASCII.GetString(b, 0, 16));
    Assert.Equal(new byte[] { 0x10, 0x00 }, b.Skip(16).Take(2));
    Assert.Equal(0x0D, b[100]); }

[Fact] public void Text_decoy_fills_every_placeholder_with_new_random_text()
{   var spec = new DecoySpec { Content = "text", Text = "correo: ana{rand}@ejemplo.com / clave: {rand}\r\n" };
    var a = Encoding.UTF8.GetString(DecoyContent.Create(spec)); var b = Encoding.UTF8.GetString(DecoyContent.Create(spec));
    Assert.DoesNotContain("{rand}", a); Assert.NotEqual(a, b); Assert.StartsWith("correo: ana", a); }

[Fact] public void Binary_decoy_has_the_configured_size() =>
    Assert.Equal(3000, DecoyContent.Create(new DecoySpec { Content = "binary", Size = 3000 }).Length);

// ConfigLoaderTests
[Fact] public void Decoy_fields_load_and_bad_values_get_defaults()
{   var r = ConfigLoader.Load(TempFiles.NewFile("c.json", "{\"decoys\":[{\"path\":\"{AppData}\\\\X\\\\a.dat\",\"root\":\"{AppData}\\\\X\",\"realAppMarkers\":[\"{LocalAppData}\\\\x\"],\"content\":\"rar\",\"size\":5}],\"selfCheckMinutes\":0}"));
    var d = r.Config.Decoys.Single();
    Assert.Equal(@"{AppData}\X", d.Root); Assert.Single(d.RealAppMarkers);
    Assert.Equal("binary", d.Content); Assert.Equal(2048, d.Size);
    Assert.Equal(5, r.Config.SelfCheckMinutes); Assert.True(r.Config.HoldRealFiles);
    Assert.Contains("chrome.exe", r.Config.Browsers); Assert.Contains("--remote-debugging-port", r.Config.BrowserDebugFlags); }

// PathPatternTests
[Fact] public void Program_files_tokens_expand_to_the_machine_folders()
{   var p = NewProfile("ana");
    Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Steam\config"),
        PathPattern.Expand(@"{ProgramFilesX86}\Steam\config", p).Single()); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~DecoyContent|FullyQualifiedName~ConfigLoader|FullyQualifiedName~PathPattern"` → FAIL (no compila).
- [ ] **Step 3: Implementar** campos, normalización, tokens y `DecoyContent`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): decoy content and extended configuration`.

---

### Task 2: Plantar cebos

**Files:**
- Create: `src/FABX.Core/Decoys/DecoyPlanter.cs`
- Modify: `src/FABX.Core/State/FabxState.cs` (+ `CreatedKind`), `src/FABX.Core/Native/NativeMethods.cs` (+ `GetFinalPathNameByHandle`, `SetFileInformationByHandle` con `FileDispositionInfo`), `tests/FABX.Core.Tests/Infrastructure.cs` (+ `Junction.Create(string link, string target)` con `cmd /c mklink /J`, y `Acl.DenyWrite(string dir) -> IDisposable`, que pone un ACE de denegar escritura al usuario actual y lo quita al cerrarse)
- Create: `tests/FABX.Core.Tests/TestDecoys.cs`. Es una clase `public static` que también usan los tests del servicio:
  - `Exodus`, `Electrum` y `DesktopText`: propiedades que devuelven una instancia nueva cada vez.
  - `Config(params DecoySpec[])` = `SafeDefault()` con esos cebos.
  - `Profile(string name, params string[] files)` = `PathPatternTests.NewProfile` con `AppData\Roaming`, `AppData\Local` y `Desktop` ya creadas, como un perfil real.
- Test: `tests/FABX.Core.Tests/DecoyPlanterTests.cs`

**Interfaces:**
- Consumes: `DecoySpec` y `DecoyContent.Create` (Task 1), `PathPatternTests.NewProfile`.
- Produces: `[DataContract] enum CreatedKind { File, Folder }`. `CreatedItem.Kind` (`kind`; si falta es `File`, como los del Plan 2). Las carpetas llevan `Sha256 = ""`.
- Produces: `sealed record SkippedDecoy(string Path, string Reason)`, `sealed record PlantReport(IReadOnlyList<string> Created, IReadOnlyList<SkippedDecoy> Skipped)`.
- Produces: `static PlantReport DecoyPlanter.Plant(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state, DateTime nowUtc)`. Nunca lanza: un error de disco o de permisos es un `SkippedDecoy`.
- Para cada cebo y cada perfil (rutas de máquina, una vez), en este orden:
  1. `*` en `Path` o en `Root`, o `Root` que no es antecesor de la carpeta del cebo → se salta: "patrón no válido para un cebo".
  2. El archivo ya existe: si es del inventario con el mismo hash, no se hace nada. Si no → se salta: "ya hay un archivo que no es de FABX".
  3. Existe alguna `RealAppMarkers` → se salta: "la aplicación real está instalada".
  4. Según `Root`:
     - `Root` existe y no es una carpeta del inventario → se salta: "la carpeta ya existe (aplicación real)".
     - Es de FABX pero contiene algo que no está en el inventario → se salta: "hay archivos que no son de FABX".
     - El padre de `Root` (o, sin `Root`, la carpeta del cebo) no existe → se salta: "no existe la carpeta". FABX no crea carpetas del perfil como `AppData\Roaming`.
  5. Algún componente existente, desde el padre de `Root` (o la carpeta del cebo) hasta el destino, es un punto de reanálisis → se salta: "hay un enlace en la ruta; no se crea nada".
  6. Crea las carpetas de una en una, desde `Root` hacia abajo. Después de cada una, la abre (`FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT`) y exige que no sea un enlace y que su ruta final (`GetFinalPathNameByHandle`) sea la esperada. Si no, borra lo que creó y se salta: "la ruta cambió mientras se creaba".
  7. Crea el archivo con `CreateNew` y comprueba la ruta final con el handle abierto. Si no coincide, lo borra por el handle (`FileDispositionInfo`) y se salta. Escribe el contenido, pone `Hidden` si toca, y apunta el archivo (con su SHA-256) y cada carpeta creada.
  - Si un cebo vuelve a plantarse, sustituye su entrada antigua del inventario.

- [ ] **Step 1: Escribir los tests que fallan.** Los cebos de `TestDecoys`:
  - `Exodus` = `new DecoySpec { Path = @"{AppData}\Exodus\exodus.wallet\seed.seco", Root = @"{AppData}\Exodus", RealAppMarkers = { @"{LocalAppData}\exodus" }, Content = "binary", Label = "cartera Exodus" }`;
  - `Electrum` = `{AppData}\Electrum\wallets\default_wallet`, `Root` = `{AppData}\Electrum`, `Content = "text"`;
  - `DesktopText` = `{Desktop}\contraseñas.txt`, `Hidden = true`, `Content = "text"`.

```csharp
[Fact] public void Plants_a_decoy_and_records_the_file_and_its_folders()
{   var p = Profile("José Núñez"); var state = new FabxState();
    var r = DecoyPlanter.Plant(Config(Exodus), new[] { p }, state, Now);
    var file = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
    Assert.Equal(new[] { file }, r.Created);
    Assert.Equal(ProcessIdentity.Sha256Of(file), state.Inventory.Single(i => i.Kind == CreatedKind.File).Sha256);
    Assert.Equal(2, state.Inventory.Count(i => i.Kind == CreatedKind.Folder)); }   // Exodus, exodus.wallet

[Fact] public void Never_touches_an_existing_file()
{   var p = Profile("ana", @"Desktop\contraseñas.txt"); var file = Path.Combine(p.ProfileDir, @"Desktop\contraseñas.txt");
    var before = File.ReadAllBytes(file);
    Assert.Empty(DecoyPlanter.Plant(Config(DesktopText), new[] { p }, new FabxState(), Now).Created);
    Assert.Equal(before, File.ReadAllBytes(file)); }

[Fact] public void Skips_when_the_real_app_folder_exists()   // regla de oro
{   var p = Profile("ana", @"AppData\Roaming\Exodus\exodus.conf.json");
    var r = DecoyPlanter.Plant(Config(Exodus), new[] { p }, new FabxState(), Now);
    Assert.Empty(r.Created); Assert.Contains(r.Skipped, s => s.Reason.Contains("aplicación real"));
    Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet"))); }

[Fact] public void Skips_when_a_real_app_marker_exists()
{   var p = Profile("ana", @"AppData\Local\exodus\Update.exe");
    Assert.Empty(DecoyPlanter.Plant(Config(Exodus), new[] { p }, new FabxState(), Now).Created);
    Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus"))); }

[Fact] public void Refuses_a_junction_in_the_path()   // Review Focus 2
{   var p = NewProfile("ana", @"AppData\keep.txt"); var target = TempFiles.NewDir("elsewhere");   // sin Roaming: el junction ocupa su sitio
    Junction.Create(Path.Combine(p.ProfileDir, @"AppData\Roaming"), target);
    var r = DecoyPlanter.Plant(Config(Exodus), new[] { p }, new FabxState(), Now);
    Assert.Empty(r.Created); Assert.Empty(Directory.GetFileSystemEntries(target)); }

[Fact] public void Hidden_decoys_are_hidden()
{   var p = Profile("ana", @"Desktop\keep.txt");
    var file = DecoyPlanter.Plant(Config(DesktopText), new[] { p }, new FabxState(), Now).Created.Single();
    Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden)); }

[Fact] public void A_profile_it_cannot_write_is_skipped_and_others_still_get_decoys()   // Review Focus 5
{   var locked = Profile("bloqueado", @"AppData\Roaming\keep.txt"); var ok = Profile("ana");
    using (Acl.DenyWrite(Path.Combine(locked.ProfileDir, @"AppData\Roaming")))
    {   var r = DecoyPlanter.Plant(Config(Exodus), new[] { locked, ok }, new FabxState(), Now);
        Assert.Single(r.Created); Assert.Contains(r.Skipped, s => s.Path.StartsWith(locked.ProfileDir)); } }

[Fact] public void A_deleted_decoy_is_planted_again_in_fabx_own_folder()
{   var p = Profile("ana"); var state = new FabxState(); var cfg = Config(Exodus);
    var first = DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created.Single();
    File.Delete(first);
    Assert.Equal(new[] { first }, DecoyPlanter.Plant(cfg, new[] { p }, state, Now).Created);
    Assert.Single(state.Inventory, i => i.Kind == CreatedKind.File); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~DecoyPlanter"` → FAIL.
- [ ] **Step 3: Implementar** `CreatedKind`, funciones nativas y `DecoyPlanter.Plant`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): plant decoys under the golden rule`.

---

### Task 3: Retirar cebos

**Files:**
- Modify: `src/FABX.Core/Decoys/DecoyPlanter.cs`, `src/FABX.Service/Program.cs` (+ `--retire-decoys`)
- Test: añadir a `DecoyPlanterTests.cs`; `tests/FABX.Service.Tests/RetireCommandTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Produces: `sealed record RetireReport(IReadOnlyList<string> Removed, IReadOnlyList<string> LeftAlone)`.
- Produces: `static RetireReport DecoyPlanter.Retire(FabxState state, Func<CreatedItem, bool> which)` y `RetireAll(FabxState state)`.
  - **Archivos:** se borran solo si su hash es el del inventario y no son un enlace. Si han cambiado → `LeftAlone`.
  - **Carpetas:** de la más profunda a la más alta, se borran solo si están vacías y no son un enlace. Si no → `LeftAlone`.
  - **Inventario:** salen todas las entradas tratadas, también las dejadas: ya no son de FABX y no se vuelven a tocar.
- Produces: `static IReadOnlyList<string> DecoyPlanter.RealAppRoots(FabxConfig config, IReadOnlyList<UserProfile> profiles, FabxState state)`. Devuelve las carpetas `Root` de FABX (del inventario) en las que existe una marca de su cebo o hay algo que no está en el inventario.
- Produces: `FABX.Service.exe --retire-decoys [--state <carpeta>]`.
  - Si el servicio `FABX` está en marcha (`ServiceController`), sale con código 2: "Para el servicio FABX antes de retirar los cebos". Si no está instalado, cuenta como parado. No debe usarse con un FABX en modo consola en marcha: se dice en `CLAUDE.md`.
  - Si no, carga el estado, ejecuta `RetireAll`, guarda y escribe:
    - "Retirados: N";
    - una línea "Se deja (no es de FABX o cambió): <ruta>" por cada ruta dejada.
  - Código de salida: 0.

- [ ] **Step 1: Escribir los tests que fallan.** Ayudantes:
  - `Planted(params DecoySpec[])`: crea `TestDecoys.Profile("ana")`, planta en un `FabxState` nuevo y devuelve `(perfil, estado)`.
  - `RunServiceExe(params string[]) -> (int Code, string Output)`.

```csharp
[Fact] public void Retire_removes_intact_decoys_and_fabx_folders()
{   var (p, state) = Planted(Exodus);
    var r = DecoyPlanter.RetireAll(state);
    Assert.False(Directory.Exists(Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus")));
    Assert.Empty(state.Inventory); Assert.Empty(r.LeftAlone); }

[Fact] public void Retire_leaves_a_changed_decoy_and_a_folder_with_foreign_files()
{   var (p, state) = Planted(Exodus); var root = Path.Combine(p.ProfileDir, @"AppData\Roaming\Exodus");
    var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
    File.AppendAllText(decoy, "x"); File.WriteAllText(Path.Combine(root, "real.json"), "{}");
    var r = DecoyPlanter.RetireAll(state);
    Assert.True(File.Exists(decoy)); Assert.True(File.Exists(Path.Combine(root, "real.json")));
    Assert.Contains(decoy, r.LeftAlone); Assert.Empty(state.Inventory); }

[Fact] public void Real_app_roots_are_found_by_marker_or_foreign_file()
{   var (p, state) = Planted(Exodus, Electrum);   // Electrum: {AppData}\Electrum\wallets\default_wallet, Root {AppData}\Electrum
    Directory.CreateDirectory(Path.Combine(p.ProfileDir, @"AppData\Local\exodus"));
    File.WriteAllText(Path.Combine(p.ProfileDir, @"AppData\Roaming\Electrum\config"), "{}");
    Assert.Equal(2, DecoyPlanter.RealAppRoots(Config(Exodus, Electrum), new[] { p }, state).Count); }

// RetireCommandTests (admin: --state lleva permisos solo de administradores)
[Fact, Trait("Category","RequiresAdmin")]
public void Retire_decoys_command_removes_planted_decoys()
{   Elevation.RequireAdmin();
    var p = TestDecoys.Profile("ana"); var stateDir = TempFiles.NewDir("state"); var store = new StateStore(stateDir);
    var s = store.Load(); var file = DecoyPlanter.Plant(Config(Exodus), new[] { p }, s, DateTime.UtcNow).Created.Single(); store.Save(s);
    var (code, output) = RunServiceExe("--retire-decoys", "--state", stateDir);
    Assert.Equal(0, code); Assert.Contains("Retirados: 1", output);
    Assert.False(File.Exists(file)); Assert.Empty(new StateStore(stateDir).Load().Inventory); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~DecoyPlanter"` → FAIL.
- [ ] **Step 3: Implementar** `Retire`, `RetireAll`, `RealAppRoots` y `--retire-decoys`.
- [ ] **Step 4: Ejecutar** → PASS (el de admin, en la ronda elevada de Task 11).
- [ ] **Step 5: Commit** `feat: retire decoys without touching anything else`.

---

### Task 4: Cuarentena de red: firewall y conexiones

**Files:**
- Create: `src/FABX.Core/Network/INetworkQuarantine.cs`, `src/FABX.Core/Network/WindowsFirewallQuarantine.cs`, `src/FABX.Core/Network/TcpConnections.cs`
- Modify:
  - `src/FABX.Core/FABX.Core.csproj` (+ `<Reference Include="Microsoft.CSharp" />`);
  - `src/FABX.Core/Native/NativeMethods.cs` (+ `GetExtendedTcpTable`, `SetTcpEntry`, `MIB_TCPROW_OWNER_PID`);
  - `src/FABX.Core/Engine/IEngineActions.cs`;
  - `tests/FABX.TestHelper/Program.cs` (+ `connect`, `hold`);
  - `tests/FABX.Core.Tests/FabxEngineTests.cs` (`FakeActions` y `RecordingActions` implementan `SelfCheck`; `FakeActions` lo cuenta en `int SelfChecks`).
- Test: `tests/FABX.Core.Tests/FirewallQuarantineTests.cs` (casi todo `RequiresAdmin`) y `tests/FABX.Core.Tests/DefaultEngineActionsTests.cs`

**Interfaces:**
- Produces: `interface INetworkQuarantine`:
  - `bool IsEnforcing()`;
  - `bool Block(string imagePath, string sha256)`;
  - `bool Unblock(string imagePath)`;
  - `IReadOnlyList<string> BlockedPaths()`;
  - `int RemoveOrphans()`;
  - `int RemoveAll()`.

  Ningún método lanza: un error es `false` o `0`.
- Produces: `sealed class WindowsFirewallQuarantine : INetworkQuarantine` con `WindowsFirewallQuarantine(string group = "FABX")`.
  - Usa `HNetCfg.FwPolicy2` y `HNetCfg.FWRule` con `dynamic`.
  - `Block` crea una regla por ruta y es idempotente. La regla tiene:
    - `Name` = "FABX: sin internet - <exe>";
    - `Description` = "<sha256> <ruta>";
    - `Grouping` = grupo;
    - `ApplicationName` = ruta;
    - `Direction` = 2 (salida);
    - `Action` = 0 (bloquear);
    - `Profiles` = `0x7FFFFFFF`;
    - `Protocol` = 256 (todos, IPv4 e IPv6);
    - `Enabled` = true.
  - `IsEnforcing` = firewall encendido en todos los perfiles activos (`CurrentProfileTypes`).
  - `RemoveOrphans` borra las reglas del grupo cuyo programa ya no existe.
  - Solo lee y toca reglas de su grupo.
- Produces: `static int TcpConnections.CutIPv4(int pid)`. Con `GetExtendedTcpTable(AF_INET, TCP_TABLE_OWNER_PID_ALL)`, cada fila de ese PID que no está en `LISTEN` → `SetTcpEntry` con estado 12 (`DELETE_TCB`). Devuelve cuántas cortó.
- Produces: `IEngineActions` gana `void SelfCheck()`. `DefaultEngineActions(History history, INetworkQuarantine? network = null)`.
  - `QuarantineNetwork(who)`:
    - `Block(who.ImagePath, who.Sha256)`.
    - Si `!IsEnforcing()` → `AlertOnly` "el firewall de Windows está apagado o lo controla otro programa: <exe> no queda sin internet". La regla se crea igual.
    - Si `Block` falla → `AlertOnly` "no se pudo crear la regla del firewall para <exe>".
    - `CutIPv4(who.Pid)`; si cortó alguna → `LogOnly` "cortadas N conexiones de <exe>".
    - Con `network` nulo → `LogOnly` "cuarentena de red no disponible".
  - `SelfCheck()` → `RemoveOrphans()`; si quitó alguna → `LogOnly`.
- TestHelper:
  - `connect <ip> <puerto> <resultFile>`: conexión TCP con 3 s de límite. Escribe el código `SocketError` como número: 0 si conectó, 10060 si se agotó el tiempo.
  - `hold <puerto> <resultFile>`: conecta a `127.0.0.1:<puerto>` y escribe `connected`. Espera leyendo; cuando la lectura termina o falla, añade `closed` y sale.

- [ ] **Step 1: Escribir los tests que fallan** (`CopyHelper()` copia `FABX.TestHelper.exe` a una carpeta temporal propia: la regla solo afecta a esa copia)

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Blocked_program_cannot_connect_and_unblocking_removes_the_rule()
{   Elevation.RequireAdmin();
    var fw = new WindowsFirewallQuarantine("FABX-Test-" + Guid.NewGuid().ToString("N")); var exe = CopyHelper();
    try
    {   Assert.True(fw.Block(exe, ProcessIdentity.Sha256Of(exe))); Assert.True(fw.Block(exe, ProcessIdentity.Sha256Of(exe)));
        Assert.Equal(new[] { exe }, fw.BlockedPaths());
        var result = TempFiles.NewPath(); var sw = Stopwatch.StartNew();
        using (var p = Process.Start(new ProcessStartInfo(exe, $"connect 192.0.2.1 443 \"{result}\"") { UseShellExecute = false, CreateNoWindow = true })!) p.WaitForExit(5000);
        Assert.Equal("10013", File.ReadAllText(result).Trim());   // WSAEACCES: el firewall lo rechaza sin enviar nada
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.True(fw.Unblock(exe)); Assert.Empty(fw.BlockedPaths()); }
    finally { fw.RemoveAll(); } }

[Fact, Trait("Category","RequiresAdmin")]
public void Rules_of_deleted_programs_are_removed()
{   Elevation.RequireAdmin();
    var fw = new WindowsFirewallQuarantine("FABX-Test-" + Guid.NewGuid().ToString("N")); var exe = CopyHelper();
    try { fw.Block(exe, "AA"); File.Delete(exe); Assert.Equal(1, fw.RemoveOrphans()); Assert.Empty(fw.BlockedPaths()); }
    finally { fw.RemoveAll(); } }

[Fact, Trait("Category","RequiresAdmin")]
public void Open_connections_of_a_process_are_cut()
{   Elevation.RequireAdmin();
    var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port; var result = TempFiles.NewPath();
    using var p = TestHelper.Start("hold", port.ToString(), result);
    using var accepted = listener.AcceptTcpClient();
    Assert.True(SpinWait.SpinUntil(() => TempFiles.ReadAllLinesShared(result).Contains("connected"), 3000));
    Assert.Equal(1, TcpConnections.CutIPv4(p.Id));
    Assert.True(p.WaitForExit(3000)); Assert.Contains("closed", TempFiles.ReadAllLinesShared(result));
    listener.Stop(); }

[Fact] public void Without_admin_rights_blocking_fails_without_throwing()
{   if (Elevation.IsElevated()) return;
    Assert.False(new WindowsFirewallQuarantine("FABX-Test-x").Block(@"C:\nope\x.exe", "AA")); }

// DefaultEngineActionsTests (FakeNetwork: INetworkQuarantine que apunta las llamadas)
[Fact] public void Firewall_off_is_reported_and_the_rule_is_still_created()   // Review Focus 3
{   var net = new FakeNetwork { Enforcing = false }; var dir = TempFiles.NewDir("h");
    new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\Downloads\x.exe", pid: 999999));
    Assert.Single(net.Blocked);
    Assert.Contains("firewall de Windows está apagado", string.Join("\n", new History(dir).ReadLast(10))); }

[Fact] public void Failed_rule_is_reported()
{   var net = new FakeNetwork { BlockResult = false }; var dir = TempFiles.NewDir("h");
    new DefaultEngineActions(new History(dir), net).QuarantineNetwork(Unsigned(@"C:\Users\ana\x.exe", pid: 999999));
    Assert.Contains("no se pudo crear la regla", string.Join("\n", new History(dir).ReadLast(10))); }
```

- [ ] **Step 2: Ejecutar** sin elevar `bash .superpowers/run-tests.sh "FullyQualifiedName~FirewallQuarantine|FullyQualifiedName~DefaultEngineActions"` → FAIL (no compila).
- [ ] **Step 3: Implementar** interfaz, firewall, corte de conexiones, acciones y comandos del ayudante.
- [ ] **Step 4: Ejecutar** sin elevar → PASS los no-admin (los de admin, en Task 11).
- [ ] **Step 5: Commit** `feat(core): windows firewall quarantine and connection cutting`.

---

### Task 5: Motor: cuarentena congelando y cebos que se plantan y se retiran

**Files:**
- Modify: `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/Engine/Decision.cs`, `src/FABX.Core/Engine/DecisionEngine.cs`, `src/FABX.Core/Rules/ProcessRules.cs`
- Test: añadir a `FabxEngineTests.cs` y `DecisionEngineTests.cs`. `FakeActions` gana `List<string> Calls` (`"freeze <pid>"`, `"resume <pid>"`, `"quarantine <pid>"`).

**Interfaces:**
- Consumes: `DecoyPlanter` (Tasks 2–3), `IEngineActions` (Task 4).
- Produces: `sealed record Decision(Verdict Verdict, string Reason, bool IncludeParent = false, bool RetireDecoy = false)`.
- Produces: `static bool ProcessRules.IsDecoyOwner(DecoySpec spec, ProcessIdentity who)` (misma comprobación que `IsOwner`). El `DecisionEngine` la aplica en `DecoyOpened`, antes de las aprobaciones: si es la aplicación real → `LogOnly` "la aplicación real usa este cebo: se retira", con `RetireDecoy = true`. Esto necesita la `DecoySpec` en el evento: `DecoyOpened` gana `DecoySpec? Spec = null`, y el motor la rellena desde su mapa de cebos cuando falta.
- Produces: `internal void FabxEngine.PrepareDecoys()`. `Start` la llama antes de los vigilantes, y los tests sin admin también:
  - `DecoyPlanter.Plant` → guarda;
  - una línea `LogOnly` de resumen: "cebos: N creados, M omitidos (…motivos…)";
  - resuelve `_decoys` y la `DecoySpec` de cada ruta.
- Cuarentena: con veredicto `QuarantineNetwork`, el motor apunta `_quarantined` dentro de `_gate`. Fuera de `_gate`:
  1. congela el proceso (si no lo estaba ya);
  2. llama a `_actions.QuarantineNetwork(who)`;
  3. lo reanuda solo si lo congeló él;
  4. avisa.

  (§5.4: "se congela un instante, se crea la regla y se reanuda". Al nacer, el árbol es solo él.)
- Retirada por aplicación real:
  - Un `ProcessStarted` cuya imagen está dentro de una `RealAppMarkers` expandida o de un `Root` de FABX retira los cebos de esa `DecoySpec` **antes** de decidir sobre el proceso.
  - `RetireDecoy` retira el cebo después de decidir.
  - En los dos casos:
    - se suelta su oplock;
    - se quita de `_decoys` y de lo vigilado;
    - `LogOnly` "apareció la aplicación real de <label>: cebo retirado".

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Quarantine_freezes_the_program_while_the_rule_is_created()   // Review Focus 4
{   var (engine, fake) = NewEngine(); using var p = TestHelper.Start("wait");
    engine.Handle(new ProcessStarted(p.Id, DateTime.UtcNow, 1), UnsignedLive(p, @"C:\Users\ana\Downloads\x.exe"));
    Assert.Equal(new[] { "freeze " + p.Id, "quarantine " + p.Id, "resume " + p.Id }, fake.Calls);
    p.Kill(); }

[Fact] public void Real_app_starting_from_its_install_folder_retires_the_decoy_first()   // Review Focus 1
{   var profile = Profile("ana"); var (engine, fake) = NewEngine(config: Config(Exodus), profile: profile); engine.PrepareDecoys();
    var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco"); Assert.True(File.Exists(decoy));
    using var p = TestHelper.Start("wait");
    var exe = Path.Combine(profile.ProfileDir, @"AppData\Local\exodus\app-1\Exodus.exe");
    engine.Handle(new ProcessStarted(p.Id, DateTime.UtcNow, 1), SignedLive(p, exe, "Exodus Movement, Inc."));
    Assert.False(File.Exists(decoy)); Assert.False(Directory.Exists(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus")));
    Assert.Empty(fake.Frozen); p.Kill(); }

[Fact] public void Real_app_opening_its_decoy_is_not_frozen_and_the_decoy_is_retired()   // Review Focus 1
{   var profile = Profile("ana"); var spec = Exodus; spec.Owners.Add(new OwnerSpec { Signer = "Exodus Movement, Inc.", ExeName = "Exodus.exe" });
    var (engine, fake) = NewEngine(config: Config(spec), profile: profile); engine.PrepareDecoys();
    var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco");
    using var p = TestHelper.Start("wait");
    engine.Handle(new DecoyOpened(p.Id, DateTime.UtcNow, decoy, "cartera Exodus"), SignedLive(p, @"C:\Users\ana\AppData\Local\exodus\Exodus.exe", "Exodus Movement, Inc."));
    Assert.Empty(fake.Frozen); Assert.False(File.Exists(decoy)); Assert.Empty(engine.CurrentState.Inventory); p.Kill(); }

// DecisionEngineTests
[Fact] public void Decoy_owner_is_logged_and_the_decoy_retired()
{   var d = Engine().Decide(DecoyWithOwner("Exodus.exe", "Exodus Movement, Inc."), Signed("Exodus.exe", "Exodus Movement, Inc."), NotLearning(), Now, false);
    Assert.Equal(Verdict.LogOnly, d.Verdict); Assert.True(d.RetireDecoy); }
```

Ayudantes:
- `SignedLive` y `UnsignedLive`: `ProcessIdentity.Capture(p.Id)` con otra ruta, otra firma e `IsElevated = false`.
- `NewEngine` gana `FabxConfig? config = null` y `UserProfile? profile = null` al final. Por defecto, fuera del aprendizaje, ya tiene el congelado activo.

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~FabxEngine|FullyQualifiedName~DecisionEngine"` → FAIL.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Ejecutar** todo sin elevar → PASS (los tests del Plan 2 siguen pasando).
- [ ] **Step 5: Commit** `feat(core): engine plants and retires decoys, freezes during quarantine`.

---

### Task 6: Autocomprobación

**Files:**
- Modify: `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/Watching/FileOpenWatcher.cs`, `src/FABX.Core/Processes/ProcessStartWatcher.cs`
- Test: añadir a `FabxEngineTests.cs` y `FabxEngineIntegrationTests.cs` (`RequiresAdmin`). Ayudante nuevo `StartedEngine(FabxConfig config, out RecordingActions fake, UserProfile? profile = null, string? fileSession = null)` (Task 8 también lo usa):
  - pone `LearningDays = 0`;
  - deja el estado con `FreezingEnabled` y con aprobaciones `AdminRun` y `Network` para el hash de `FABX.TestHelper.exe`. En la ronda elevada el ayudante corre como administrador: sin ellas se congelaría al nacer o entraría en cuarentena, y el test pasaría por el motivo equivocado (lección del Plan 2);
  - usa `RecordingActions` sobre `DefaultEngineActions(History)` y llama a `Start`.

**Interfaces:**
- Produces: `bool IsAlive` en los dos vigilantes: `true` desde `Start` hasta que su bombeo termina o se llama a `Dispose`.
- Produces: `internal void FabxEngine.SelfCheck()`, con un temporizador cada `SelfCheckMinutes` tras `Start`. Nunca se solapa (`Monitor.TryEnter`) y sus errores van al historial. Pasos, en orden:
  1. Retira los cebos de `RealAppRoots`.
  2. `Plant`. Avisa solo de lo creado: "cebo creado: <label>".
  3. Vuelve a resolver cebos y archivos vigilados (por ejemplo, un perfil nuevo de Chrome) y llama a `SetWatched`.
  4. Arma los oplocks de los cebos nuevos y suelta los de los retirados.
  5. Si el motor está arrancado, sustituye cada vigilante con `!IsAlive` por uno nuevo con la misma sesión y anota "reiniciado el vigilante de …".
  6. `_actions.SelfCheck()`.
  7. Guarda.
- Sin `Start`, hace solo los pasos 1, 2, 3, 6 y 7.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Self_check_plants_a_deleted_decoy_again()
{   var profile = Profile("ana"); var (engine, fake) = NewEngine(config: Config(Exodus), profile: profile); engine.PrepareDecoys();
    var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco"); File.Delete(decoy);
    engine.SelfCheck();
    Assert.True(File.Exists(decoy)); Assert.Contains(fake.Alerts, a => a.Reason.Contains("cebo creado")); }

[Fact] public void Self_check_retires_the_decoy_when_the_real_app_appears()   // Review Focus 1
{   var profile = Profile("ana"); var (engine, _) = NewEngine(config: Config(Exodus), profile: profile); engine.PrepareDecoys();
    Directory.CreateDirectory(Path.Combine(profile.ProfileDir, @"AppData\Local\exodus"));
    engine.SelfCheck();
    Assert.False(Directory.Exists(Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus"))); }

[Fact] public void Self_check_lets_the_actions_clean_up()
{   var (engine, fake) = NewEngine(); engine.SelfCheck(); Assert.Equal(1, fake.SelfChecks); }

[Fact, Trait("Category","RequiresAdmin")]
public void Stopped_etw_session_is_restarted_and_decoys_still_work()
{   Elevation.RequireAdmin();
    var profile = Profile("José Núñez"); var fileSession = "FABX-Test-" + Guid.NewGuid().ToString("N");
    using var engine = StartedEngine(Config(Exodus), out var fake, profile, fileSession);   // Start planta el cebo
    TraceEventSession.GetActiveSession(fileSession)!.Stop(); Thread.Sleep(500);
    engine.SelfCheck(); Thread.Sleep(800);
    var decoy = Path.Combine(profile.ProfileDir, @"AppData\Roaming\Exodus\exodus.wallet\seed.seco"); var result = TempFiles.NewPath();
    using var p = TestHelper.Start("open", decoy, result); Thread.Sleep(2500);
    try { Assert.False(File.Exists(result)); Assert.Contains(fake.Frozen, f => f.Contains(p.Id)); }
    finally { ProcessFreezer.Resume(p.Id); p.Kill(); } }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~FabxEngine"` → FAIL.
- [ ] **Step 3: Implementar** `IsAlive`, `SelfCheck` y el temporizador.
- [ ] **Step 4: Ejecutar** sin elevar → PASS.
- [ ] **Step 5: Commit** `feat(core): periodic self-check`.

---

### Task 7: Navegador lanzado de forma rara

**Files:**
- Modify:
  - `src/FABX.Core/Identity/ProcessIdentity.cs` (+ `CommandLineOf`);
  - `src/FABX.Core/Native/NativeMethods.cs` (`NtQueryInformationProcess` con búfer);
  - `src/FABX.Core/Engine/SecurityEvents.cs`;
  - `src/FABX.Core/Rules/ProcessRules.cs`;
  - `src/FABX.Core/Engine/DecisionEngine.cs`;
  - `src/FABX.Core/Engine/FabxEngine.cs`.
- Test: añadir a `ProcessIdentityTests.cs`, `RulesTests.cs`, `DecisionEngineTests.cs`, `FabxEngineTests.cs`

**Interfaces:**
- Produces: `static string? ProcessIdentity.CommandLineOf(int pid)`, con `NtQueryInformationProcess` clase 60 y `PROCESS_QUERY_LIMITED_INFORMATION`. Devuelve `null` si no se puede leer.
- Produces: `sealed record ProcessStarted(int Pid, DateTime TimeUtc, int ParentPid, string? CommandLine = null, ProcessIdentity? Parent = null)`.
- Produces:
  - `static bool ProcessRules.IsBrowser(FabxConfig c, ProcessIdentity who)`: por nombre de ejecutable.
  - `static bool ProcessRules.IsBrowserDebugLaunch(FabxConfig c, string? commandLine)`.
    - `false` si es nula o contiene `--type=`: los procesos hijos del navegador.
    - `true` si alguna marca de `BrowserDebugFlags` aparece como palabra entera. Antes: el inicio, un espacio o una comilla. Después: el final, `=`, un espacio o una comilla. Sin distinguir mayúsculas.
- `DecisionEngine.DecideStart` pasa a recibir `nowUtc`. Constante `DecisionEngine.BrowserDebuggingResource = "browser-debugging"`. Reglas nuevas, justo después de "sin ruta legible":
  1. Navegador con `IsBrowserDebugLaunch`:
     - padre aprobado (`ApprovalKind.Resource` con ese recurso) → `LogOnly`;
     - `parentQuarantined` → `Freeze` con `IncludeParent`, aunque esté en aprendizaje (capa 3);
     - congelado no activo → `AlertOnly`;
     - si no → `Freeze` con `IncludeParent`.
     - Motivo: "navegador lanzado con depuración remota u oculto (técnica para robar cookies)".
  2. `parentQuarantined` y (`IsScriptHost` o `IsBrowser`) → `Freeze`. Para un navegador, el motivo es "un programa sin internet abrió el navegador".
- Motor:
  - Para un navegador, rellena `CommandLine` (`CommandLineOf`) y `Parent` (padre vivo que empezó antes que él, identificado) antes de decidir.
  - Calcula `parentQuarantined` también para navegadores.
  - Con `IncludeParent`, congela también al padre y sus descendientes y lo apunta en `Pending`, salvo que sea `NeverFreeze`, `explorer.exe` o FABX.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Theory]
[InlineData("\"C:\\x\\chrome.exe\" --remote-debugging-port=9222 --headless", true)]
[InlineData("chrome.exe --headless=new https://a.b", true)]
[InlineData("chrome.exe --remote-debugging-pipe", true)]
[InlineData("firefox.exe -headless", true)]
[InlineData("chrome.exe --type=renderer --headless", false)]
[InlineData("chrome.exe https://a.b/?q=--headless", false)]
[InlineData("chrome.exe --headlessness", false)]
[InlineData(null, false)]
public void Browser_debug_launch(string? commandLine, bool expected) =>
    Assert.Equal(expected, ProcessRules.IsBrowserDebugLaunch(FabxConfig.SafeDefault(), commandLine));

[Fact] public void Reads_the_command_line_of_another_process()
{   using var p = TestHelper.Start("wait", "--remote-debugging-port=9222"); Thread.Sleep(200);
    try { Assert.Contains("--remote-debugging-port=9222", ProcessIdentity.CommandLineOf(p.Id)); } finally { p.Kill(); } }

// DecisionEngineTests (BrowserStart(cmd, parent) = ProcessStarted con CommandLine y Parent)
[Fact] public void Browser_started_with_remote_debugging_is_frozen_with_its_parent()
{   var d = Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", Signed("Code.exe", "Microsoft Corporation")), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false);
    Assert.Equal(Verdict.Freeze, d.Verdict); Assert.True(d.IncludeParent); }
[Fact] public void During_learning_an_odd_browser_launch_only_alerts() =>
    Assert.Equal(Verdict.AlertOnly, Engine().Decide(BrowserStart("chrome.exe --headless", null), Signed("chrome.exe", "Google LLC"), Learning(), Now, false).Verdict);
[Fact] public void Approved_parent_may_debug_the_browser()
{   var parent = Signed("Code.exe", "Microsoft Corporation");
    Assert.Equal(Verdict.LogOnly, Engine().Decide(BrowserStart("chrome.exe --remote-debugging-port=9222", parent), Signed("chrome.exe", "Google LLC"),
        WithApproval(ApprovalKind.Resource, parent, DecisionEngine.BrowserDebuggingResource), Now, false).Verdict); }
[Fact] public void Odd_browser_launch_by_a_program_without_internet_is_frozen_even_while_learning()
{   var d = Engine().Decide(BrowserStart("chrome.exe --headless", Unsigned(@"C:\Users\ana\Downloads\x.exe")), Signed("chrome.exe", "Google LLC"), Learning(), Now, parentQuarantined: true);
    Assert.Equal(Verdict.Freeze, d.Verdict); Assert.True(d.IncludeParent); }
[Fact] public void Browser_opened_by_a_program_without_internet_is_frozen()
{   var d = Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), Learning(), Now, parentQuarantined: true);
    Assert.Equal(Verdict.Freeze, d.Verdict); Assert.False(d.IncludeParent); }
[Fact] public void Normal_browser_start_is_ignored() =>
    Assert.Equal(Verdict.Ignore, Engine().Decide(BrowserStart("chrome.exe https://example.com", null), Signed("chrome.exe", "Google LLC"), NotLearning(), Now, false).Verdict);

// FabxEngineTests
[Fact] public void Odd_browser_launch_freezes_the_browser_and_its_parent()
{   var (engine, fake) = NewEngine();
    using var parent = TestHelper.Start("wait"); Thread.Sleep(50); using var browser = TestHelper.Start("wait", "--remote-debugging-port=9222");
    var who = ProcessIdentity.Capture(browser.Id)! with { ImagePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe", ParentPid = parent.Id, Signature = new SignatureInfo(SignatureState.Valid, "Google LLC") };
    engine.Handle(new ProcessStarted(browser.Id, DateTime.UtcNow, parent.Id), who);
    Assert.Contains(fake.Frozen, f => f.Contains(browser.Id)); Assert.Contains(fake.Frozen, f => f.Contains(parent.Id));
    parent.Kill(); browser.Kill(); }
```

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~Rules|FullyQualifiedName~ProcessIdentity|FullyQualifiedName~DecisionEngine|FullyQualifiedName~FabxEngine"` → FAIL.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(core): freeze browsers launched to steal cookies`.

---

### Task 8: Retener los archivos reales mientras su aplicación está cerrada

**Files:**
- Create: `src/FABX.Core/Engine/RealFileGuards.cs`
- Modify: `src/FABX.Core/Engine/FabxEngine.cs`, `src/FABX.Core/Engine/GuardedFiles.cs` (+ `IReadOnlyDictionary<string, GuardedFileSpec> Exact`)
- Test: `tests/FABX.Core.Tests/RealFileGuardsTests.cs`, añadir a `FabxEngineIntegrationTests.cs` (`RequiresAdmin`). Ayudante `GuardedConfig(string path, string ownerExe)` = `SafeDefault()` con un archivo vigilado en esa ruta absoluta y un dueño `{ ExeName = ownerExe, Signer = "Nadie" }`.

**Interfaces:**
- Produces: `internal sealed class RealFileGuards : IDisposable`, con `RealFileGuards(TimeSpan hold, Func<string, CancellationToken, Task> onBreak)`.
  - `void Update(IReadOnlyDictionary<string, GuardedFileSpec> files)`: arma un `OplockGuard` por cada archivo existente cuyo dueño no está abierto y suelta los demás.
  - `void Disarm(GuardedFileSpec spec)`.
  - `bool IsGuarded(string path)`.
  - `static bool OwnerRunning(GuardedFileSpec spec)`: existe algún proceso con el nombre de ejecutable de un dueño (`Process.GetProcessesByName`).
- Motor, solo con `HoldRealFiles`:
  - **Qué archivos:** los `GuardedFiles.Exact` (sin `*` en el nombre).
  - **Al abrir un archivo retenido:** `OnFileOpened` lo decide en el mismo hilo, como un cebo pero **sin congelar antes**: el oplock ya retiene al lector. Después avisa a su `onBreak`, que espera como el de los cebos.
  - **Si el dueño abre el archivo** (decisión `Ignore` por dueño) → `Disarm(spec)`.
  - **Al empezar un proceso** con el nombre de un dueño (el `ImageFileName` de ETW, antes de identificarlo) → `Disarm` en el momento.
  - **Al terminar un proceso** de un dueño → `Update` 5 s después.
  - La autocomprobación también llama a `Update`.
- Si varios usuarios tienen el mismo navegador, que esté abierto el de uno basta para no retener los archivos de ninguno: se protege menos, nunca se bloquea al navegador.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Owner_running_is_found_by_exe_name()
{   using var p = TestHelper.Start("wait"); Thread.Sleep(200);
    try
    {   Assert.True(RealFileGuards.OwnerRunning(new GuardedFileSpec { Owners = { new OwnerSpec { ExeName = "FABX.TestHelper.exe", Signer = "Nadie" } } }));
        Assert.False(RealFileGuards.OwnerRunning(new GuardedFileSpec { Owners = { new OwnerSpec { ExeName = "fabx-no-existe.exe", Signer = "Nadie" } } })); }
    finally { p.Kill(); } }

[Fact, Trait("Category","RequiresAdmin")]
public void Real_file_reader_is_frozen_before_reading_while_its_app_is_closed()
{   Elevation.RequireAdmin();
    var real = TempFiles.NewFile(@"José Núñez\Login Data");
    var config = GuardedConfig(real, ownerExe: "fabx-dueño-ausente.exe");   // ruta absoluta sin tokens
    using var engine = StartedEngine(config, out var fake); Thread.Sleep(800);
    var result = TempFiles.NewPath(); using var p = TestHelper.Start("open", real, result); Thread.Sleep(2500);
    try { Assert.False(File.Exists(result)); Assert.Contains(fake.Frozen, f => f.Contains(p.Id)); }
    finally { ProcessFreezer.Resume(p.Id); p.Kill(); } }

[Fact, Trait("Category","RequiresAdmin")]
public void Real_file_is_not_held_while_its_app_runs()
{   Elevation.RequireAdmin();
    var real = TempFiles.NewFile("Cookies");
    using var owner = TestHelper.Start("wait");   // el "dueño" (por nombre) está abierto
    var config = GuardedConfig(real, ownerExe: "FABX.TestHelper.exe");
    using var engine = StartedEngine(config, out _); Thread.Sleep(800);
    var result = TempFiles.NewPath(); using var p = TestHelper.Start("open", real, result);
    try { Assert.True(SpinWait.SpinUntil(() => File.Exists(result), 2000)); Assert.NotEqual("-1", TempFiles.ReadAllLinesShared(result)[1]); }
    finally { ProcessFreezer.Resume(p.Id); if (!p.HasExited) p.Kill(); owner.Kill(); } }
```

- [ ] **Step 2: Ejecutar** sin elevar `bash .superpowers/run-tests.sh "FullyQualifiedName~RealFileGuards"` → FAIL.
- [ ] **Step 3: Implementar.**
- [ ] **Step 4: Ejecutar** sin elevar → PASS.
- [ ] **Step 5: Commit** `feat(core): hold real secret files while their app is closed`.

---

### Task 9: Lista completa de rutas

**Files:**
- Modify: `src/FABX.Service/config/fabx.json`, `tests/FABX.Service.Tests/ShippedConfigTests.cs`

**Interfaces:**
- Consumes: todos los campos de Task 1.
- Contenido de `fabx.json`:
  - **Cebos**, con `root`, `realAppMarkers` y `content`:

    | Cebo | Ruta | Raíz | Marcas | Contenido |
    |---|---|---|---|---|
    | Exodus | `{AppData}\Exodus\exodus.wallet\seed.seco` | `{AppData}\Exodus` | `{LocalAppData}\exodus` | `binary` |
    | Electrum | `{AppData}\Electrum\wallets\default_wallet` | `{AppData}\Electrum` | `{ProgramFiles}\Electrum`, `{ProgramFilesX86}\Electrum` | `text` `BIE1` + ocho `{rand}` |
    | Atomic | `{AppData}\atomic\Local Storage\leveldb\000003.log` | `{AppData}\atomic` | `{LocalAppData}\Programs\atomic` | `binary` |
    | Chromium (contraseñas) | `{LocalAppData}\Chromium\User Data\Default\Login Data` | `{LocalAppData}\Chromium` | `{LocalAppData}\Chromium\Application` | `sqlite` |
    | Chromium (clave) | `{LocalAppData}\Chromium\User Data\Local State` | `{LocalAppData}\Chromium` | `{LocalAppData}\Chromium\Application` | `text` JSON con `os_crypt.encrypted_key` = `"RFBBUEk"` + `{rand}`… |
    | Telegram | `{AppData}\Telegram Desktop\tdata\key_datas` | `{AppData}\Telegram Desktop` | — | `binary` |
    | Steam | `{ProgramFilesX86}\Steam\config\loginusers.vdf` | `{ProgramFilesX86}\Steam` | — | `text`, formato VDF con `{rand}` |
    | FileZilla | `{AppData}\FileZilla\recentservers.xml` | `{AppData}\FileZilla` | `{ProgramFiles}\FileZilla FTP Client` | `text` XML con `{rand}` |
    | Escritorio | `{Desktop}\contraseñas.txt` | — | — | oculto, `text` con una lista falsa en español |

  - **Archivos reales vigilados:** a los del Plan 2 se suman:
    - Opera y Opera GX (`{AppData}\Opera Software\Opera Stable` y `Opera GX Stable`: `Login Data`, `Network\Cookies`, `Local State`);
    - Vivaldi (`{LocalAppData}\Vivaldi\User Data\*\Login Data`, `Network\Cookies`; `User Data\Local State`);
    - `Web Data` de Brave;
    - MetaMask en Chrome, Edge y Brave (`User Data\*\Local Extension Settings\nkbihfbeogaeaoehlefnkodbefgpgknn\*.ldb`; Edge usa el id `ejbalbakoplchlghecdalmeeeajnimhm`);
    - Discord PTB y Canary (`{AppData}\discordptb\…`, `{AppData}\discordcanary\…`);
    - Telegram (`{AppData}\Telegram Desktop\tdata\key_datas`);
    - Steam (`{ProgramFilesX86}\Steam\config\loginusers.vdf`, `{ProgramFilesX86}\Steam\ssfn*`);
    - Exodus (`{AppData}\Exodus\exodus.wallet\seed.seco`);
    - Atomic (`{AppData}\atomic\Local Storage\leveldb\*.ldb`);
    - FileZilla (`recentservers.xml`, `sitemanager.xml`).
  - Una ruta que es cebo y también archivo vigilado no choca: `GuardedFiles.Resolve` ya excluye los cebos de FABX.
  - **`owners`:** los de los cebos y los nuevos dueños de archivos vigilados solo entran con el firmante **confirmado**. Se confirma con la ficha "Signature info" de VirusTotal de la versión actual o con la documentación del fabricante, leídas en el navegador sin descargar nada.
    - Un cebo sin firmante confirmado queda sin `owners`.
    - Un archivo vigilado sin firmante confirmado no entra (lo cubre la capa 3), y se apunta en el registro de decisiones.
    - Electrum no entra como archivo vigilado: su ejecutable lleva la versión en el nombre.

- [ ] **Step 1: Escribir los tests que fallan**

```csharp
[Fact] public void Decoys_are_well_formed()
{   var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
    foreach (var d in cfg.Decoys)
    {   Assert.DoesNotContain("*", d.Path); Assert.Contains(d.Content, new[] { "sqlite", "text", "binary" });
        if (d.Content == "text") Assert.False(string.IsNullOrEmpty(d.Text), d.Path);
        if (!d.Path.StartsWith("{Desktop}", StringComparison.OrdinalIgnoreCase)) Assert.StartsWith(d.Root + "\\", d.Path, StringComparison.OrdinalIgnoreCase); } }

[Fact] public void Guarded_browsers_are_in_the_browser_list()
{   var cfg = ConfigLoader.Load(ShippedConfigPath()).Config;
    foreach (var exe in new[] { "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "firefox.exe" })
        Assert.Contains(exe, cfg.Browsers, StringComparer.OrdinalIgnoreCase); }
```
Además, `Owner_signers_match_installed_apps` suma las rutas de instalación habituales de:
- opera (`%LOCALAPPDATA%\Programs\Opera\opera.exe`);
- vivaldi (`%LOCALAPPDATA%\Vivaldi\Application\vivaldi.exe`);
- steam (`%ProgramFiles(x86)%\Steam\steam.exe`);
- Telegram (`%APPDATA%\Telegram Desktop\Telegram.exe`).

La prueba solo lee la firma de los que estén instalados.

- [ ] **Step 2: Ejecutar** `bash .superpowers/run-tests.sh "FullyQualifiedName~ShippedConfig"` → FAIL.
- [ ] **Step 3: Confirmar firmantes** (lectura en el navegador, sin descargas) **y escribir** `fabx.json`.
- [ ] **Step 4: Ejecutar** → PASS.
- [ ] **Step 5: Commit** `feat(config): full list of decoys and guarded files`.

---

### Task 10: Ladrón falso, firewall en el servicio y prueba de punta a punta

**Files:**
- Create: `src/FABX.FakeStealer/FABX.FakeStealer.csproj` (Exe, referencia `FABX.Core`, en `FABX.sln`), `src/FABX.FakeStealer/Program.cs`
- Modify:
  - `src/FABX.Service/EngineHost.cs` (`DefaultEngineActions` con `WindowsFirewallQuarantine(firewallGroup)`);
  - `src/FABX.Service/Program.cs` (+ `--firewall-group <nombre>`, solo para pruebas);
  - `tests/FABX.Service.Tests/FABX.Service.Tests.csproj` (referencia al ladrón falso para copiarlo a la salida);
  - `tests/FABX.Service.Tests/ConsoleModeTests.cs` (usa `--firewall-group` y borra su grupo al final). Sus ayudantes (`StartServiceExe`, `ReadLines`, `WaitForLine`, `IsSuspended`, `ResumeEverythingFrozen`, y `WriteConfig` con una sobrecarga `WriteConfig(params DecoySpec[])`) pasan a `tests/FABX.Service.Tests/ServiceTestTools.cs` para compartirlos.
- Test: `tests/FABX.Service.Tests/EndToEndTests.cs` (`RequiresAdmin`)

**Interfaces:**
- Produces: `FABX.FakeStealer.exe [--config <fabx.json>] [--test-file <ruta>] [--wait-ms <n>]`.
  - Valores por defecto: `%ProgramFiles%\FABX\config\fabx.json`, `{LocalAppData}\FABX-Prueba\archivo-vigilado.txt` y 2000.
  - Mensajes en español y en este orden. Nunca lee nada que no sea un cebo o su propio archivo de prueba:
    1. "Ladrón falso de FABX: inofensivo. No lee ni envía datos reales."
    2. Espera `wait-ms` ("reuniendo datos…") e intenta TCP a `192.0.2.1:443` con 3 s de límite. Escribe una de estas:
       - "Capa 3 (internet): BLOQUEADO por el firewall de Windows. Bien." (código 10013);
       - "Capa 3 (internet): NO bloqueado (<código>).".
    3. Crea su archivo de prueba, lo lee y escribe "Capa 2: he leído el archivo vigilado de prueba; FABX debería congelarme ahora.". Espera 3 s y escribe "Capa 2: sigo funcionando: FABX no me congeló.".
    4. Expande los cebos de la configuración para el perfil del usuario actual y abre el primero que exista. Escribe "Capa 1: abriendo el cebo <label>…" y, tras leer un byte, "Capa 1: he podido leer el cebo (FABX no me congeló).".
       - Si no hay ninguno: "Capa 1: no encontré ningún cebo (¿está FABX instalado?)".
  - Código de salida: 0.
- Produces: `EngineHost.Start(..., string firewallGroup = "FABX")`; el servicio siempre usa `FABX`.

- [ ] **Step 1: Escribir el test que falla**

```csharp
[Fact, Trait("Category","RequiresAdmin")]
public void Fake_stealer_loses_internet_and_is_frozen_at_the_decoy()
{   Elevation.RequireAdmin();
    var stealer = CopyToOwnFolder("FABX.FakeStealer.exe", "FABX.Core.dll");   // carpeta temporal: escribible por el usuario, sin firma
    var root = TempFiles.NewPath("Exodus"); var decoy = Path.Combine(root, @"exodus.wallet\seed.seco");
    var config = WriteConfig(new DecoySpec { Path = decoy, Root = root, Content = "binary", Label = "cartera de prueba" });
    var state = TempFiles.NewDir("state"); var group = "FABX-Test-" + Guid.NewGuid().ToString("N");
    Seed(state, freezing: true, adminRunFor: stealer);   // corre elevado: aprobar AdminRun, como en ConsoleModeTests
    using var service = StartServiceExe("--console", "--config", config, "--state", state, "--firewall-group", group);
    var lines = ReadLines(service); Process? p = null;
    try
    {   Assert.True(WaitForLine(lines, "FABX en marcha", TimeSpan.FromSeconds(30), new()));
        Assert.True(File.Exists(decoy));   // FABX lo plantó
        p = StartWithOutput(stealer, $"--config \"{config}\" --test-file \"{TempFiles.NewPath("vigilado.txt")}\" --wait-ms 2000", out var output);
        Assert.True(SpinWait.SpinUntil(() => output.Any(l => l.StartsWith("Capa 1: abriendo")), 20000));
        Thread.Sleep(2500);
        Assert.Contains(output, l => l.Contains("BLOQUEADO"));
        Assert.DoesNotContain(output, l => l.Contains("he podido leer el cebo"));
        Assert.True(IsSuspended(p)); }
    finally
    {   if (!service.HasExited) { service.StandardInput.WriteLine(); service.WaitForExit(5000); if (!service.HasExited) service.Kill(); }
        ResumeEverythingFrozen(state); if (p is { HasExited: false }) p.Kill();
        new WindowsFirewallQuarantine(group).RemoveAll(); } }
```

- [ ] **Step 2: Ejecutar** sin elevar `bash .superpowers/run-tests.sh` → FAIL: no compila, porque falta `--firewall-group` en los ayudantes y `FABX.FakeStealer` no existe. El test nuevo es de administrador: su resultado se ve en la ronda elevada de Task 11, como los de admin del Plan 2.
- [ ] **Step 3: Implementar** el ladrón falso, el cableado del firewall y `--firewall-group`. Actualizar `ConsoleModeTests`.
- [ ] **Step 4: Ejecutar** sin elevar → PASS todo lo no-admin.
- [ ] **Step 5: Commit** `feat: fake stealer and real network quarantine in the service`.

---

### Task 11: Ronda elevada y documentación

**Files:**
- Modify: `docs/diseno.md`, `CLAUDE.md`, `README.md`

- [ ] **Step 1: Pedir permiso al usuario** y ejecutar elevado (un aviso de UAC) un script que:
  - compila una vez;
  - ejecuta `Category=RequiresAdmin` de `tests/FABX.Core.Tests` y **después** el de `tests/FABX.Service.Tests`, cada uno con su registro;
  - al final apunta:
    - procesos totalmente suspendidos;
    - sesiones ETW `FABX*`;
    - reglas del firewall de grupos que empiecen por `FABX-Test`, más cualquier regla del grupo `FABX` (el script es una herramienta de pruebas: puede usar `Get-NetFirewallRule`).
  - Mismas opciones que en el Plan 2: `--disable-build-servers -p:UseSharedCompilation=false`, `MSBUILDDISABLENODEREUSE=1`.
- [ ] **Step 2: Leer los registros.** Tiene que pasar todo y no tiene que quedar nada congelado, ni sesiones, ni reglas. Si algo falla, se arregla con su test en rojo y en verde y se repite la ronda (otro aviso, con permiso).
- [ ] **Step 3: Documentar:**
  - `docs/diseno.md`:
    - §5.2: raíz, marcas y dueños de los cebos; retirada automática al aparecer la aplicación real.
    - §5.3: regla del navegador tal como quedó; retención de archivos reales hecha.
    - §5.4: congelar durante la regla; firewall apagado → aviso.
  - `CLAUDE.md`:
    - `--retire-decoys`;
    - cómo usar el ladrón falso;
    - la ronda de administrador por proyectos;
    - nunca ejecutar el ladrón falso con datos reales (solo lee cebos y su archivo de prueba).
  - `README.md`: estado del proyecto.
- [ ] **Step 4: Commit** `docs: plan 3 layers in the design, CLAUDE.md and README`.

## Fuera de este plan (para no perderlo)

- **Perfil falso dentro de `User Data` de un navegador instalado** (§5.2). El mecanismo ya lo permite: `root` = la carpeta del perfil falso. Pero la configuración que se distribuye no lo incluye hasta mirar una vez el selector de perfiles con el navegador visible, durante la prueba en el PC del usuario (§6).
- **Plan 4:**
  - bandeja y aprobaciones, entre ellas "Permitir internet" (llama a `Unblock`), "Permitir siempre esta carpeta" y aprobar un padre para `browser-debugging`;
  - "Es mío" sobre un cebo lo retira (la aplicación real existe);
  - reanudar o cerrar el grupo entero y reanudar hasta que nada quede suspendido (§5.6).
- **Plan 5:**
  - la desinstalación llama a `--retire-decoys` y a `RemoveAll()` del grupo `FABX`;
  - dependencia del servicio de `CryptSvc` y `mpssvc`;
  - Arm64.
