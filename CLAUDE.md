# FABX — instrucciones para Claude

FABX (Fake Antivirus Blocker by Xia): bloqueador de ladrones de información para Windows 11 con cebos, guardia de archivos reales y cuarentena de internet.

- Diseño aprobado: `docs/diseno.md` (es la autoridad). Planes: `docs/superpowers/plans/`.
- Delegar: skills `sonnet-programar` (código) y `haiku-repetitivo` (trabajo mecánico).

## Compilar y probar (PowerShell)

Si la carpeta del repo tiene una ruta larga, .NET Framework no carga ensamblados de más de 260 caracteres: compila en una carpeta corta con `FABX_OUT`.

```powershell
$env:FABX_OUT = "$env:LOCALAPPDATA\Temp\fabx"
dotnet build -c Release
dotnet test --arch x64 --filter "Category!=RequiresAdmin"
```

Tests que necesitan administrador (`Category=RequiresAdmin`): se ejecutan en una ventana elevada, solo con permiso del usuario (el aviso de UAC lo acepta él):

```powershell
dotnet test --arch x64 --filter "Category=RequiresAdmin"
```

Elevados, añade `--disable-build-servers -p:UseSharedCompilation=false` (y `MSBUILDDISABLENODEREUSE=1`): si no, la ventana elevada se queda esperando a los procesos de compilación. Los tests elevados aprueban `AdminRun` para el ayudante de pruebas: corren como administrador y, sin esa aprobación, la regla "sin firma y elevado" lo congela al arrancar.

## Probar el servicio a mano (modo consola, ventana de administrador)

```powershell
& "$env:FABX_OUT\FABX.Service\bin\Release\net481\win-x64\FABX.Service.exe" --console --config <fabx.json> --state <carpeta vacía propia>
```

Escribe `FABX en marcha` cuando está listo y para con Enter o Ctrl+C (los procesos congelados siguen congelados). Usa sesiones ETW propias (`FABX-Console-*`), así que no le quita las suyas al servicio instalado, pero **no lo ejecutes con el servicio en marcha**: cada uno vería las aperturas de cebos del otro como de un proceso ajeno. **Nunca** apuntes `--state` a una carpeta con archivos tuyos (se niega, pero no lo intentes): le pone permisos solo para SYSTEM y Administradores. Solo vigila como cebo los archivos del inventario de `state.json` (los que crea FABX, Plan 3); un archivo real en la ruta de un cebo se deja en paz.

Para quitar los cebos: `FABX.Service.exe --retire-decoys [--state <carpeta>]`, como administrador. Se niega (código 2) si el servicio FABX está en marcha. **No lo ejecutes con un FABX en modo consola en marcha** sobre el mismo `--state`: cada uno guardaría su propio inventario.

## Reglas

- Target `net481`, x64, Windows 11 22H2+. C# moderno con polyfills en `src/FABX.Core/Polyfills.cs`.
- El producto **no hace ninguna conexión de red**. Dependencias solo oficiales de Microsoft.
- Prohibido: ofuscar, empaquetar, inyectar en otros procesos, lanzar PowerShell, claves `Run`, tocar Defender, descargar o ejecutar código.
- **Nunca tocar datos reales del usuario**: tests y mediciones usan carpetas temporales propias. Cualquier cambio de sistema (auditoría) se restaura exactamente.
- Código e identificadores en inglés; documentación en español (README en español e inglés).
- Commits pequeños por tarea. No subir a GitHub sin que el usuario lo haya pedido.
