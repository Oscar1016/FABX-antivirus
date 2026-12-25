# FABX — instrucciones para Claude

FABX (Fake Antivirus Blocker by Xia): bloqueador de ladrones de información para Windows 11 con cebos y guardia de archivos reales. Solo actúa ante un robo; nunca bloquea por precaución.

- Proyectos: `installer/` (el instalador `.msi` con WiX 5: `FABX.Installer.wixproj` y las acciones `FABX.Installer.Actions`), `src/FABX.Core` (motor, canal `Ipc/`), `src/FABX.Service` (servicio y modo consola), `src/FABX.Ui` (textos es/en, tema, vistas y ventanas WinForms), `src/FABX.Tray` (icono de bandeja, sin privilegios), `src/FABX.Approve` (ayudante con `requireAdministrator` que confirma las aprobaciones), `src/FABX.FakeStealer`, y los tests en `tests/` (`FABX.Core.Tests`, `FABX.Service.Tests`, `FABX.Ui.Tests`).
- Diseño aprobado: `docs/diseno.md` (es la autoridad). Planes: `docs/superpowers/plans/`.
- Delegar: skills `sonnet-programar` (código) y `haiku-repetitivo` (trabajo mecánico).

## Compilar y probar (PowerShell)

Si la carpeta del repo tiene una ruta larga, .NET Framework no carga ensamblados de más de 260 caracteres: compila en una carpeta corta con `FABX_OUT`.

```powershell
$env:FABX_OUT = "$env:LOCALAPPDATA\Temp\fabx"
dotnet build -c Release
dotnet test tests/FABX.Core.Tests --arch x64 --filter "Category!=RequiresAdmin"
dotnet test tests/FABX.Service.Tests --arch x64 --filter "Category!=RequiresAdmin"
dotnet test tests/FABX.Ui.Tests --arch x64 --filter "Category!=RequiresAdmin"   # abre ventanas: en GitHub, no en el PC del usuario
dotnet test tests/FABX.Installer.Tests --arch x64
```

`dotnet build -c Release` genera dos `.msi` en `$FABX_OUT\dist\`: `FABX-<versión>-x64-es.msi` y `FABX-<versión>-x64-en.msi` (uno por idioma; mismo `UpgradeCode` y, para una misma versión, mismo `ProductCode`: la misma versión en el otro idioma no se instala, Windows dice que ya está instalada; una versión más nueva, en cualquiera de los dos idiomas, actualiza a la anterior). **Nunca ejecutes `msiexec` en el PC del usuario** (ni instalar, ni desinstalar, ni reparar): `tests/FABX.Installer.Tests` solo lee los `.msi` en modo lectura. Instalar y desinstalar de verdad se prueba únicamente en el CI (máquina desechable).

No uses `--no-build` con `dotnet test`: `dotnet build` no actualiza la salida x64 de los tests, y se probaría código viejo.

Tests que necesitan administrador (`Category=RequiresAdmin`): se ejecutan en una ventana elevada, solo con permiso del usuario (el aviso de UAC lo acepta él):

```powershell
dotnet test tests/FABX.Core.Tests --arch x64 --filter "Category=RequiresAdmin" --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test tests/FABX.Service.Tests --arch x64 --filter "Category=RequiresAdmin" --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test tests/FABX.Ui.Tests --arch x64 --filter "Category=RequiresAdmin" --blame-hang-timeout 5m --blame-hang-dump-type none
```

Elevados también van de uno en uno (Core, Service y Ui, nunca en paralelo), y se añade `--disable-build-servers -p:UseSharedCompilation=false` (y `MSBUILDDISABLENODEREUSE=1`): si no, la ventana elevada se queda esperando a los procesos de compilación. `--blame-hang-timeout` corta un test colgado a los 5 minutos: si no, una ronda colgada sigue horas con un FABX vigilando el PC.

- **Un proyecto detrás de otro:** primero `tests/FABX.Core.Tests`, después `tests/FABX.Service.Tests` y por último `tests/FABX.Ui.Tests`, nunca en paralelo. Si van en paralelo, el motor de un proyecto ve y congela los programas del otro. Dentro de `FABX.Service.Tests` los tests ya van uno detrás de otro (lo fija el propio proyecto): dos FABX en consola se quitan las sesiones ETW y se congelan los programas.
- **Solo los programas del test:** el FABX en consola de los tests recibe `--only-descendants-of <PID del test>` y solo actúa sobre los programas que lanza el test; los del usuario no los toca. Un test nunca abre un cebo él mismo (ni para ver si existe): sería una apertura de cebo, y sin ese límite congelaría al propio test.
- **Arrancar no tiene consecuencias (desde la 0.3.0):** ni los ayudantes de pruebas (el ladrón, etc.) ni las copias de `FABX.Approve.exe` y `FABX.Tray.exe` necesitan aprobaciones para arrancar: ya no existen la regla "sin firma y elevado" ni la cuarentena de internet por precaución. Un ayudante sin firma se congela solo cuando toca un cebo o un archivo vigilado, que es justo lo que miran los tests.
- **Probar el vigilante de descongelados:** `FABX.TestHelper resume <pid>` llama a `NtResumeProcess` sobre ese proceso, como haría un ladrón con un segundo proceso. Solo en tests elevados y sobre los procesos del propio test.
- **Nada debe quedar:** cada test congela solo sus propios procesos o descongela lo que quedó en `Pending`. Cada test usa su propio grupo del firewall (`FABX-Test-<guid>`) y lo borra al final. Al acabar la ronda, comprueba que no quedan procesos suspendidos, sesiones ETW `FABX*` ni reglas de grupos `FABX-Test*` o `FABX`.

## Probar el servicio a mano (modo consola, ventana de administrador)

```powershell
& "$env:FABX_OUT\FABX.Service\bin\Release\net481\win-x64\FABX.Service.exe" --console --config <fabx.json> --state <carpeta vacía propia>
```

Escribe `FABX en marcha` cuando está listo y para con Enter o Ctrl+C (los procesos congelados siguen congelados). Usa sesiones ETW propias (`FABX-Console-*`), así que no le quita las suyas al servicio instalado. Se niega (código 2) si el servicio FABX u otro FABX en consola está en marcha: cada uno vería las aperturas de cebos del otro como de un proceso ajeno, y dos en consola se quitarían las sesiones. Vigila todo el PC: congela de verdad cualquier programa que abra un cebo. **Nunca** apuntes `--state` a una carpeta con archivos tuyos (se niega, pero no lo intentes): le pone permisos solo para SYSTEM y Administradores. Solo vigila como cebo los archivos del inventario de `state.json` (los que crea FABX, Plan 3); un archivo real en la ruta de un cebo se deja en paz.

En modo consola, FABX ya no crea reglas del firewall (0.3.0), pero al arrancar quita las de su grupo que quedaran de versiones anteriores. Los tests pasan `--firewall-group FABX-Test-<guid>`; solo se admiten `FABX` o nombres que empiecen por `FABX-Test-`. Con un grupo de prueba, `--only-descendants-of <pid>` limita FABX a los programas que lanza ese proceso (nunca al proceso mismo).

Para quitar los cebos: `FABX.Service.exe --retire-decoys [--state <carpeta>]`, como administrador. Se niega (código 2) si el servicio FABX está en marcha. **No lo ejecutes con un FABX en modo consola en marcha** sobre el mismo `--state`: cada uno guardaría su propio inventario.

## Bandeja y ayudante de aprobaciones

- `FABX.Tray.exe` (uno por sesión, sin privilegios) y `FABX.Approve.exe` (elevado) hablan con el servicio por el canal `\\.\pipe\FABX`. El servicio solo atiende a los `FABX.Tray.exe` y `FABX.Approve.exe` de la carpeta de su propio ejecutable, y solo si en esa carpeta escriben únicamente SYSTEM, Administradores y TrustedInstaller. Una carpeta de salida de compilación no lo cumple: por eso los tests usan `--trusted-clients <carpeta>`.
- `--trusted-clients <carpeta>`: **solo para tests**. En modo consola, con un grupo `FABX-Test-*` (si no, se niega), la carpeta indicada hace de carpeta de confianza. Nunca la apuntes a una carpeta tuya.
- **Nunca arranques `FABX.Approve.exe` fuera de un test:** sale el aviso de Windows (UAC) y, si se acepta, una ventana de confirmación; solo el usuario presente decide.
- Galería de ventanas, para mirarlas con ojos: `FABX_SHOTS=<carpeta> dotnet test tests/FABX.Ui.Tests --arch x64 --filter Gallery` pinta cada ventana en un PNG con datos inventados. Sin la variable no hace nada. En el PC del usuario no: usa las imágenes que deja el CI (ver más abajo).

## Ladrón falso

`FABX.FakeStealer.exe [--config <fabx.json>] [--test-file <ruta>] [--wait-ms <n>]` hace lo que haría un ladrón, de forma inofensiva, y dice en español qué hizo cada capa:
- intenta conectar con `192.0.2.1:443` (TEST-NET-1, que no lleva a ningún sitio);
- lee su propio archivo de prueba (`{LocalAppData}\FABX-Prueba\archivo-vigilado.txt`, vigilado en el `fabx.json` que se distribuye);
- abre, sin leerlo, el primer cebo que encuentre.

Nunca lee un cebo ni un archivo real, y nunca envía nada. Aun así, **no lo apuntes con `--config` a una configuración cuyas rutas de cebo sean archivos reales tuyos**: solo debe abrir cebos y su archivo de prueba.

## CI

- `.github/workflows/build.yml` (GitHub Actions, `windows-2025`): compila, pasa las pruebas sin administrador, las de administrador (`RequiresAdmin`, de una en una) y el ciclo real de instalar, actualizar y desinstalar el `.msi` (`FABX_DISPOSABLE_MACHINE=1`), y empaqueta los dos `.msi`, el zip del ladrón falso y `SHA256SUMS.txt`. Con una etiqueta `v*` crea una Release en borrador.
- La instalación real (`Category=Installs`) **se ejecuta solo allí, nunca en el PC del usuario** (el runner es una máquina desechable). Las pruebas de administrador también corren allí; en el PC del usuario solo con su permiso, como arriba.
- **Las pruebas que abren ventanas (`tests/FABX.Ui.Tests` y la galería) no se ejecutan en el PC del usuario:** se abren en su pantalla. Se compilan aquí y se pasan en GitHub: el trabajo `coverage` las ejecuta y deja las imágenes de todas las ventanas en el artefacto `fabx-gallery` (`gh run download <id> -n fabx-gallery`).
- **Pruebas con datos al azar** (`Fuzz*Tests`): semillas fijas. `FABX_FUZZ_SEEDS=n` pasa las semillas de 1 a n, para buscar fallos nuevos.
- El trabajo `coverage` mide cuánto código pasan las pruebas sin administrador y lo escribe en el resumen del run (`.github/scripts/coverage-summary.ps1`). Es informativo: si falla, no para nada. Cada Release lleva además la lista de componentes (`FABX-<versión>-sbom.spdx.json`).
- Ver un run: `gh run list --branch <rama>`; si falla, `gh run view <id> --log-failed`. Si falla una prueba, la carpeta de logs se sube como artefacto `fabx-test-logs`.
- `.github/workflows/codeql.yml`: análisis estático de seguridad (CodeQL) del C# y de los propios workflows, sin compilar, en cada push a `main`, en cada pull request y los lunes. Los resultados salen en la pestaña Security del repositorio (`gh api repos/Oscar1016/FABX-antivirus/code-scanning/alerts`).
- **Firmar antes de publicar** (desde la 0.7.0): los FABX instalados solo aceptan una versión cuyo `SHA256SUMS.txt` esté firmado. Con el borrador ya creado por la etiqueta, el usuario ejecuta `tools\release\Sign-Release.ps1 <versión>` y escribe la contraseña que pide Windows; después se publica. La clave privada está solo en su PC y en su copia de seguridad: nunca la pidas, la leas ni la muevas. La pública está en `src/FABX.Tray/ReleaseSignature.cs`.
- `.github/dependabot.yml`: Dependabot propone cada lunes, como pull requests, las nuevas versiones de las acciones y de los paquetes NuGet (agrupadas). WiX se queda en la 5: las versiones mayores de `WixToolset.*` se ignoran (la 6 y la 7 cobran una cuota). **Nunca fusiones un pull request de Dependabot sin el permiso del usuario**, aunque el CI esté en verde.

## Reglas

- Target `net481`, x64, Windows 11 22H2+. C# moderno con polyfills en `src/FABX.Core/Polyfills.cs`.
- La única conexión de red del producto es la de las versiones nuevas (`src/FABX.Tray/UpdateSource.cs`, diseño §5.8, pedida por el usuario en la 0.6.0): solo la bandeja, solo a GitHub, sin enviar datos, y se puede apagar. **Ni el servicio ni el ayudante elevado se conectan nunca.** Dependencias solo oficiales de Microsoft.
- Las palabras que delatan a un ladrón van en `src/FABX.Tray/config/rasgos.json`, nunca en el código: un antivirus podría tomar a FABX por lo que busca (`ThiefStoryTests` lo comprueba).
- Prohibido: ofuscar, empaquetar, inyectar en otros procesos, lanzar PowerShell, claves `Run`, tocar Defender, descargar o ejecutar código (salvo el instalador publicado de FABX, cuando el usuario pulsa "Actualizar").
- **Nunca tocar datos reales del usuario**: tests y mediciones usan carpetas temporales propias. Cualquier cambio de sistema (auditoría) se restaura exactamente.
- Código e identificadores en inglés; documentación en español (README en español e inglés).
- Formato uniforme: `dotnet format whitespace FABX.sln` antes de subir; el CI falla si algo no lo cumple.
- Commits pequeños por tarea. No subir a GitHub sin que el usuario lo haya pedido.
