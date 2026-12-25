# Firma de código del instalador

El instalador de FABX **todavía no está firmado**: Windows avisa de "editor desconocido" y con Smart App Control activado no se puede instalar. No confundir con la firma de las actualizaciones (§5.8 del [diseño](diseno.md)), que sí existe desde la 0.7.0 y que comprueba el propio FABX.

La opción gratuita para un proyecto de código abierto es [SignPath Foundation](https://signpath.org/). La solicitud la tiene que hacer quien mantiene el proyecto, con su cuenta, desde el botón "Apply" de esa página. La revisan a mano y pueden decir que no: no publican un mínimo de usuarios, pero piden "cierta reputación comprobable".

**Decisión del 25 de diciembre de 2026: más adelante,** cuando FABX tenga usuarios. El formulario (<https://signpath.org/apply>) obliga a demostrar que el proyecto "se usa mucho o es de confianza" (noticias, descargas, estadísticas de GitHub, conversaciones), y todavía no es así. No frena ninguna versión.

## Qué piden y cómo está FABX

(Condiciones leídas en <https://signpath.org/terms.html> el 25 de diciembre de 2026.)

| Condición | FABX |
|---|---|
| Licencia de código abierto (OSI), sin doble licencia comercial | Sí: MIT |
| Sin componentes que no sean de código abierto | **A consultar:** `KernelTraceControl.dll` y `msdia140.dll`, de Microsoft, vienen con el paquete `Microsoft.Diagnostics.Tracing.TraceEvent` y no son de código abierto |
| Proyecto mantenido y ya publicado en la forma que se va a firmar | Sí |
| La página de descarga explica qué hace | Sí: README |
| Sin malware ni herramientas de ataque; detectar ladrones está permitido | Sí. El ladrón falso de las pruebas es inofensivo y no se firmaría |
| Respeta la privacidad, y lo que envíe se puede apagar | Sí: solo pregunta a GitHub por versiones nuevas |
| Avisa de los cambios en el sistema y se puede desinstalar | Sí |
| Compilación automática y comprobable desde el repositorio | Sí: GitHub Actions, con atestación de origen |
| Nombre de producto y versión en todos los archivos | Sí: `Directory.Build.props` |
| Verificación en dos pasos en GitHub y en SignPath | **Lo comprueba quien mantiene el proyecto** |
| Texto "Code signing policy" en la página del proyecto | Preparado abajo: se pone cuando acepten |

## Lo que pregunta el formulario

- **Del proyecto:** nombre, repositorio, página, página de descarga (tiene que decir que FABX usa SignPath Foundation), política de privacidad, resumen de una frase, categoría, descripción, **reputación**, tipo de responsable y sistema de compilación (GitHub Actions).
- **De quien lo mantiene:** nombre, apellidos, correo y cómo conoció SignPath. Las casillas y el envío son cosa suya.
- En la reputación, solo datos ciertos: buena parte de las descargas de las versiones son de las propias pruebas del CI y no cuentan como usuarios.

## Texto para la solicitud

> FABX (Fake Antivirus Blocker by Xia) is a free, MIT-licensed blocker for Windows 11 against information stealers. It plants decoy files where stealers look, guards the real password, cookie and session files, and freezes the unsigned program or script that opens them, so that the user can decide. It does not scan, does not replace Windows Defender and sends no data. The installers are built by GitHub Actions from the public repository, with build provenance attestations.
>
> Repository: https://github.com/Oscar1016/FABX-antivirus · Files to sign: `FABX.Service.exe`, `FABX.Tray.exe`, `FABX.Approve.exe`, `FABX.Core.dll`, `FABX.Ui.dll` and the two `.msi` installers.

## Texto para el README, cuando acepten

> ## Code signing policy
>
> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).
>
> - Committers, reviewers and approvers: [Oscar1016](https://github.com/Oscar1016)
> - Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The only connection FABX makes asks GitHub once a day which is the latest version; it carries no data and can be turned off in Settings.

## Qué cambia en FABX cuando haya certificado

- El trabajo `build` envía a firmar los programas y los `.msi`, con la aprobación a mano de cada versión, **antes** de calcular `SHA256SUMS.txt`.
- El README y las notas de versión dejan de decir que no está firmado.
- Un certificado no quita el aviso de SmartScreen el primer día: Windows también mira cuánta gente ha descargado el archivo.
