# FABX — Fake Antivirus Blocker by Xia

> **Versión 0.4.0:** descárgala en [Releases](https://github.com/Oscar1016/FABX-antivirus/releases/latest). No está firmada: lee antes [Instalar](#instalar). · **Version 0.4.0:** download it from [Releases](https://github.com/Oscar1016/FABX-antivirus/releases/latest). It is not code-signed: read [Install](#install) first.

**ES** — FABX es un bloqueador gratuito y de código abierto contra los programas que roban contraseñas, cookies, sesiones de Roblox y Discord y carteras de cripto en Windows 11. Pone cebos falsos donde buscan estos ladrones, vigila tus archivos reales y congela al instante al programa que intente robarlos, antes de que lea nada. No se mete en lo que instalas ni en lo que ejecutas: solo actúa cuando algo toca tus secretos. No sustituye a Windows Defender: úsalo junto a él.

**EN** — FABX is a free, open-source blocker for Windows 11 against infostealers that grab passwords, cookies, Roblox and Discord sessions and crypto wallets. It plants decoys where stealers look, guards your real secret files, and instantly freezes whatever tries to steal them, before it reads anything. It stays out of what you install and run: it only acts when something touches your secrets. It does not replace Windows Defender: use it alongside it.

![La ventana de FABX / The FABX window](docs/img/ventana.png)

## Estado / Status

**ES** — Hecho:
- pruebas de viabilidad: ETW + oplocks congelan al ladrón antes de que lea un byte del cebo (30/30);
- el motor como servicio de Windows: reglas de decisión, estado, historial y modo consola;
- las tres capas de verdad:
  - cebos que FABX planta solo donde no está la aplicación real, y que retira cuando aparece;
  - sin internet con el firewall de Windows para los programas nuevos sin firmar (hasta la 0.2.0; retirado en la 0.3.0);
  - navegadores lanzados para robar cookies, congelados junto con quien los lanzó;
  - archivos reales retenidos mientras su aplicación está cerrada;
  - autocomprobación cada 5 minutos;
- la bandeja y las aprobaciones (Plan 4):
  - icono de bandeja con avisos al momento, ventanas con los botones del diseño e historial;
  - lo que bloquea (cerrar, mantener bloqueado) se hace con un clic; lo que deja pasar ("Es mío", "Confío", "Permitir internet") pide el aviso de Windows (UAC) y una ventana de confirmación que ningún programa puede pulsar;
  - cerrar un programa y poner su archivo en cuarentena, aprobaciones que se pueden quitar, y propuesta de activar el congelado al acabar el aprendizaje;
  - textos en español e inglés, tema claro y oscuro;
- un ladrón falso inofensivo para probarlo;
- el instalador y la integración continua (Plan 5):
  - un `.msi` por idioma (español e inglés): servicio con reinicio automático, bandeja al iniciar sesión y desinstalación que deja Windows como estaba;
  - GitHub compila, prueba (también lo que necesita administrador) y prueba instalar, actualizar y desinstalar de verdad en una máquina desechable;
- la ventana principal (0.2.0): doble clic en el icono (una X verde) y ves si estás protegido, las tres capas y la actividad reciente;
- solo actúa ante un robo (0.3.0): congela desde el primer día a los programas sin firma (o intérpretes como PowerShell) que tocan tus secretos o manejan tu navegador; los firmados solo avisan. Ya no congela instaladores ni deja sin internet a nada por precaución, y el aviso sale siempre delante;
- más difícil de burlar (0.4.0): el ladrón pillado pierde internet al congelarse, si otro programa lo despierta se cierra y va a la cuarentena, los cebos varían y parecen antiguos, y FABX gasta menos CPU. Qué cubre y qué no: [docs/amenazas.md](docs/amenazas.md).

Versión actual: 0.4.0.

**EN** — Done:
- feasibility tests: ETW + oplocks freeze the stealer before it reads a byte of the decoy (30/30);
- the engine as a Windows service: decision rules, state, history and console mode;
- the three layers for real:
  - decoys FABX plants only where the real app is missing, and retires when it appears;
  - no internet through the Windows Firewall for new unsigned programs (until 0.2.0; removed in 0.3.0);
  - browsers launched to steal cookies, frozen together with whatever launched them;
  - real files held while their app is closed;
  - a self-check every 5 minutes;
- the tray and approvals (Plan 4):
  - a tray icon with instant alerts, windows with the buttons from the design, and a history;
  - what blocks (close, keep blocked) takes one click; what lets something through ("It is mine", "I trust it", "Allow internet") asks for the Windows prompt (UAC) and a confirmation window no program can click;
  - closing a program and quarantining its file, approvals that can be removed, and a proposal to turn freezing on when learning ends;
  - texts in Spanish and English, light and dark theme;
- a harmless fake stealer to test it;
- the installer and continuous integration (Plan 5):
  - one `.msi` per language (Spanish and English): a service that restarts itself, the tray at sign-in, and an uninstall that leaves Windows as it was;
  - GitHub builds, tests (admin-only tests too) and really installs, upgrades and uninstalls FABX on a throw-away machine;
- the main window (0.2.0): double-click the icon (a green X) to see whether you are protected, the three layers and recent activity;
- it only acts on theft (0.3.0): from day one it freezes unsigned programs (or interpreters such as PowerShell) that touch your secrets or drive your browser; signed ones only warn. It no longer freezes installers or cuts anything off the internet as a precaution, and its alert always comes to the front;
- harder to fool (0.4.0): a caught stealer loses its internet when frozen, if another program wakes it up it is closed and quarantined, decoys vary and look old, and FABX uses less CPU. What it covers and what it does not: [docs/amenazas.md](docs/amenazas.md) (in Spanish).

Current version: 0.4.0.

## Instalar

**ES**
- **Necesitas:** Windows 11 22H2 o posterior y .NET Framework 4.8.1 (viene con Windows 11 22H2). Si Smart App Control está **activado**, Windows bloquearía FABX (no está firmado): el instalador lo dice y no instala. FABX no te pide que lo apagues.
- **Descarga** de la página Releases el `.msi` de tu idioma (`FABX-0.4.0-x64-es.msi` o `-en.msi`) y `SHA256SUMS.txt`.
- **Comprueba el archivo.** En PowerShell: `Get-FileHash .\FABX-0.4.0-x64-es.msi -Algorithm SHA256`. El resultado tiene que ser igual al de `SHA256SUMS.txt`. Si no lo es, no lo abras.
- **Doble clic** en el `.msi`. Windows dirá "Windows protegió su PC" porque FABX no está firmado. Solo si el hash coincide: **Más información** y **Ejecutar de todas formas**.
- **Acepta el aviso de Windows (UAC).** Se instala en `C:\Program Files\FABX` (la carpeta no se puede cambiar).
- **Después:**
  - el servicio FABX ya está en marcha y arranca con Windows;
  - el icono de la bandeja (una X verde) aparece al iniciar sesión. **Doble clic en él** abre la ventana de FABX; también la abre "FABX" en el menú Inicio y la casilla "Abrir FABX ahora" al terminar la instalación;
  - **protege desde el primer minuto:** un programa sin firma (o un intérprete como PowerShell) que abre un cebo, tus contraseñas, cookies o sesiones, o maneja tu navegador, se congela al instante y te pregunta qué hacer. Un programa firmado que lo hace solo te avisa;
  - instalar y usar tus programas no cambia nada: FABX no congela instaladores ni deja a nadie sin internet por precaución.
- Windows Defender sigue activo. FABX no lo toca.

## Probar con el ladrón falso

**ES**
- Descarga `FABX-FakeStealer-0.4.0.zip` y descomprímelo en una carpeta tuya (por ejemplo, Descargas).
- Ejecuta `FABX.FakeStealer.exe`. Hace lo que haría un ladrón, pero sin hacer daño, y te cuenta en español qué pasó en cada capa:
  - intenta conectar con `192.0.2.1`, una dirección de documentación que no lleva a ningún sitio;
  - lee su propio archivo de prueba (`%LocalAppData%\FABX-Prueba\archivo-vigilado.txt`);
  - abre, sin leerlo, un cebo.

  FABX lo congela en cuanto toca su archivo de prueba (no lleva firma) y te sale la ventana de alarma.
- Nunca lee un cebo ni un archivo real, y nunca envía nada.

## Desinstalar

**ES**
- **Configuración → Aplicaciones → Aplicaciones instaladas → FABX → Desinstalar.**
- Si FABX tiene programas congelados, pregunta si cerrarlos (**Sí**, recomendado) o dejarlos seguir sin la protección de FABX (**No**). También avisa de que se borrarán los archivos de la cuarentena.
- Quita: la bandeja, los cebos que creó y siguen intactos, las reglas de firewall del grupo `FABX`, las sesiones de FABX, el servicio, los accesos directos y `C:\ProgramData\FABX`. Los archivos tuyos no se tocan.
- Si no pudo quitar algo, lo dice, y el aviso depende de lo que pasó con `C:\ProgramData\FABX`:
  - **se conserva:** vuelve a instalar FABX y a desinstalarlo y termina la limpieza;
  - **el estado está dañado:** los cebos de una instalación anterior pueden seguir en su sitio; sigue los pasos a mano de abajo;
  - **se borró, pero algo quedó:** lo que queda se lista en el aviso; sigue los pasos a mano de abajo.
- **Si activaste Smart App Control después de instalar** y bloquea el código del desinstalador, puede quedar algo. Quítalo a mano, en PowerShell como administrador, por este orden:
  1. si el servicio sigue ahí: `sc.exe stop FABX` y después `sc.exe delete FABX`;
  2. `Remove-NetFirewallRule -Group FABX` (las reglas de internet de FABX);
  3. los cebos son archivos falsos e inofensivos: sus rutas están en la lista `inventory` de `C:\ProgramData\FABX\state.json`. Bórralos antes de borrar la carpeta;
  4. borra la carpeta `C:\ProgramData\FABX`.
- Windows Defender sigue activo en todo momento: FABX nunca lo toca.

## Cuánto consume

**ES** — Medido en la máquina de GitHub (2 núcleos), con FABX instalado, durante tres minutos en reposo:
- servicio: 0,41 s, 0,95 s y 0,42 s de CPU en cada minuto, mientras arrancaban 15, 47 y 10 programas (FABX revisa cada programa que arranca); el minuto central fue el 0,35 % de esa máquina;
- memoria: 35 MB el servicio + 25 MB la bandeja = 61 MB.
El coste depende de lo que hace el PC: FABX revisa cada programa que arranca y ve cada archivo que se abre (sin leerlo). En otras medidas, con solo 4 programas por minuto, el servicio usó entre 0,47 y 0,66 s por minuto. En un PC de 8 núcleos eso es alrededor del 0,1 %. No hay escaneos en segundo plano.

---

**EN**

## Install

- **You need:** Windows 11 22H2 or later and .NET Framework 4.8.1 (it comes with Windows 11 22H2). If Smart App Control is **on**, Windows would block FABX (it is not signed): the installer says so and does not install. FABX never asks you to turn it off.
- **Download** from the Releases page the `.msi` for your language (`FABX-0.4.0-x64-en.msi` or `-es.msi`) and `SHA256SUMS.txt`.
- **Check the file.** In PowerShell: `Get-FileHash .\FABX-0.4.0-x64-en.msi -Algorithm SHA256`. The result must equal the one in `SHA256SUMS.txt`. If it does not, do not open the file.
- **Double-click** the `.msi`. Windows will say "Windows protected your PC" because FABX is not signed. Only if the hash matches: **More info**, then **Run anyway**. (On a Spanish Windows the text is "Windows protegió su PC", "Más información", "Ejecutar de todas formas".)
- **Accept the Windows prompt (UAC).** It installs into `C:\Program Files\FABX` (the folder cannot be changed).
- **Afterwards:**
  - the FABX service is running and starts with Windows;
  - the tray icon (a green X) appears at sign-in. **Double-click it** to open the FABX window; "FABX" in the Start menu and the "Open FABX now" box at the end of setup open it too;
  - **it protects from the first minute:** an unsigned program (or an interpreter such as PowerShell) that opens a decoy, your passwords, cookies or sessions, or drives your browser, is frozen at once and FABX asks you what to do. A signed program doing it only gets you a warning;
  - installing and using your programs changes nothing: FABX does not freeze installers or cut anything off the internet as a precaution.
- Windows Defender stays on. FABX does not touch it.

## Try it with the fake stealer

- Download `FABX-FakeStealer-0.4.0.zip` and unzip it into a folder of yours (for example Downloads).
- Run `FABX.FakeStealer.exe`. It does what a stealer would, harmlessly, and tells you (in Spanish) what happened in each layer:
  - it tries to connect to `192.0.2.1`, an address reserved for documentation that goes nowhere;
  - it reads its own test file (`%LocalAppData%\FABX-Prueba\archivo-vigilado.txt`);
  - it opens a decoy without reading it.

  FABX freezes it as soon as it touches its test file (it is unsigned) and the alert window appears.
- It never reads a decoy or a real file, and never sends anything.

## Uninstall

- **Settings → Apps → Installed apps → FABX → Uninstall.**
- If FABX has frozen programs, it asks whether to close them (**Yes**, recommended) or let them go on without FABX's protection (**No**). It also says the quarantined files will be deleted.
- It removes: the tray, the decoys it created that are still intact, the Windows Firewall rules of the `FABX` group, the FABX sessions, the service, the shortcuts and `C:\ProgramData\FABX`. Your own files are never touched.
- If it could not remove something, it says so, and the warning depends on what happened to `C:\ProgramData\FABX`:
  - **it is kept:** install FABX again and uninstall it again and the cleanup finishes;
  - **the state is damaged:** the decoys of an earlier install may still be in place; follow the manual steps below;
  - **it was deleted but something was left:** what is left is listed in the warning; follow the manual steps below.
- **If you turned Smart App Control on after installing** and it blocks the uninstaller's code, something may be left. Remove it by hand, in PowerShell as administrator, in this order:
  1. if the service is still there: `sc.exe stop FABX`, then `sc.exe delete FABX`;
  2. `Remove-NetFirewallRule -Group FABX` (FABX's internet rules);
  3. the decoys are harmless fake files: their paths are in the `inventory` list of `C:\ProgramData\FABX\state.json`. Delete them before deleting the folder;
  4. delete the folder `C:\ProgramData\FABX`.
- Windows Defender stays on the whole time: FABX never touches it.

## Resource use

Measured on GitHub's machine (2 cores), with FABX installed, over three idle minutes:
- service: 0.41 s, 0.95 s and 0.42 s of CPU in each minute, while 15, 47 and 10 programs started (FABX checks every program that starts); the middle minute was 0.35 % of that machine;
- memory: 35 MB the service + 25 MB the tray = 61 MB.
The cost depends on what the PC is doing: FABX checks every program that starts and sees every file that is opened (without reading it). In other runs, with only 4 programs a minute, the service used 0.47 to 0.66 s a minute. On an 8-core PC that is about 0.1 %. There are no background scans.

Licencia / License: MIT.
