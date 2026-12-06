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

## Reglas

- Target `net481`, x64, Windows 11 22H2+. C# moderno con polyfills en `src/FABX.Core/Polyfills.cs`.
- El producto **no hace ninguna conexión de red**. Dependencias solo oficiales de Microsoft.
- Prohibido: ofuscar, empaquetar, inyectar en otros procesos, lanzar PowerShell, claves `Run`, tocar Defender, descargar o ejecutar código.
- **Nunca tocar datos reales del usuario**: tests y mediciones usan carpetas temporales propias. Cualquier cambio de sistema (auditoría) se restaura exactamente.
- Código e identificadores en inglés; documentación en español (README en español e inglés).
- Commits pequeños por tarea. No subir a GitHub sin que el usuario lo haya pedido.
