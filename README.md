# FABX — Fake Antivirus Blocker by Xia

> **Versión 0.7.1:** descárgala en [Releases](https://github.com/Oscar1016/FABX-antivirus/releases/latest). No está firmada: lee antes [Instalar](#instalar). · **Version 0.7.1:** download it from [Releases](https://github.com/Oscar1016/FABX-antivirus/releases/latest). It is not code-signed: read [Install](#install) first.

**ES** — FABX es un bloqueador gratuito y de código abierto contra los programas que roban contraseñas, cookies, sesiones de Roblox y Discord y carteras de cripto en Windows 11. Pone cebos falsos donde buscan estos ladrones, vigila tus archivos reales y congela al instante al programa que intente robarlos, antes de que lea nada. No se mete en lo que instalas ni en lo que ejecutas: solo actúa cuando algo toca tus secretos. No sustituye a Windows Defender: úsalo junto a él.

**EN** — FABX is a free, open-source blocker for Windows 11 against infostealers that grab passwords, cookies, Roblox and Discord sessions and crypto wallets. It plants decoys where stealers look, guards your real secret files, and instantly freezes whatever tries to steal them, before it reads anything. It stays out of what you install and run: it only acts when something touches your secrets. It does not replace Windows Defender: use it alongside it.

![La ventana de FABX / The FABX window](docs/img/ventana.png)

## Qué hace / What it does

**ES**
- **Cebos:** planta contraseñas, sesiones y carteras falsas donde buscan los ladrones, solo donde no tienes la aplicación de verdad. Quien los abre queda al descubierto.
- **Tus archivos de verdad:** vigila quién abre las contraseñas, cookies y sesiones de tus navegadores, Discord, Roblox, Telegram, Steam y tus carteras. Mientras la aplicación está cerrada, nadie los lee sin que FABX lo decida antes. Da igual con qué truco escriba la ruta el ladrón.
- **Tu navegador:** congela a quien lo abre a escondidas para sacarle las cookies, y al navegador que abrió.
- **Al ladrón pillado** lo congela antes de que lea, le quita internet y te pregunta. Si otro programa intenta despertarlo, lo cierra y pone su archivo en cuarentena.
- **Te explica qué ha pasado:** por qué congeló un programa, qué buscaba y qué más sabe hacer ese programa ("puede enviar lo que encuentre a un canal de Discord"). Lo averigua leyendo su archivo en tu PC, sin ejecutarlo ni enviarlo a ningún sitio.
- **Bloquear es un clic; dejar pasar, no:** "Es mío" y "Confío" piden el aviso de Windows (UAC) y una ventana que ningún programa puede pulsar.
- **Un programa firmado** que toca lo mismo solo provoca un aviso: así no se rompen los navegadores que importan contraseñas ni las copias de seguridad.
- **Te avisa de las versiones nuevas** y las instala con un botón, si tú quieres. Es lo único para lo que se conecta a internet: pregunta a GitHub una vez al día, no envía ningún dato y se puede apagar.
- **No escanea en segundo plano** y no toca Windows Defender.

Qué cubre y qué no, sin adornos: [modelo de amenazas](docs/amenazas.md). Cómo funciona por dentro: [diseño](docs/diseno.md). Novedades de cada versión: [Releases](https://github.com/Oscar1016/FABX-antivirus/releases).

**EN**
- **Decoys:** it plants fake passwords, sessions and wallets where stealers look, only where you do not have the real app. Whatever opens them gives itself away.
- **Your real files:** it watches who opens the passwords, cookies and sessions of your browsers, Discord, Roblox, Telegram, Steam and your wallets. While the app is closed, nobody reads them before FABX has decided, whatever trick the stealer uses to spell the path.
- **Your browser:** it freezes whatever opens it behind your back to take its cookies, and the browser it opened.
- **A caught stealer** is frozen before it reads, loses its internet, and FABX asks you. If another program tries to wake it up, FABX closes it and quarantines its file.
- **It explains what happened:** why it froze a program, what it was after and what else that program can do ("it can send what it finds to a Discord channel"). It finds out by reading its file on your PC, without running it or sending it anywhere.
- **Blocking takes one click; letting something through does not:** "It is mine" and "I trust it" ask for the Windows prompt (UAC) and a window no program can click.
- **A signed program** that touches the same things only gets you a warning, so browsers importing passwords and backup tools keep working.
- **It tells you about new versions** and installs them with one button, if you want. That is the only thing it connects to the internet for: it asks GitHub once a day, sends no data and can be turned off.
- **It does not scan in the background** and does not touch Windows Defender.

What it covers and what it does not, plainly: [threat model](docs/amenazas.md) (in Spanish). How it works inside: [design](docs/diseno.md) (in Spanish). What is new in each version: [Releases](https://github.com/Oscar1016/FABX-antivirus/releases).

## Instalar

**ES**
- **Necesitas:** Windows 11 22H2 o posterior y .NET Framework 4.8.1 (viene con Windows 11 22H2). Si Smart App Control está **activado**, Windows bloquearía FABX (no está firmado): el instalador lo dice y no instala. FABX no te pide que lo apagues.
- **Descarga** de la página Releases el `.msi` de tu idioma (`FABX-0.7.1-x64-es.msi` o `-en.msi`) y `SHA256SUMS.txt`.
- **Comprueba el archivo.** En PowerShell: `Get-FileHash .\FABX-0.7.1-x64-es.msi -Algorithm SHA256`. El resultado tiene que ser igual al de `SHA256SUMS.txt`. Si no lo es, no lo abras.
- **Doble clic** en el `.msi`. Windows dirá "Windows protegió su PC" porque FABX no está firmado. Solo si el hash coincide: **Más información** y **Ejecutar de todas formas**.
- **Acepta el aviso de Windows (UAC).** Se instala en `C:\Program Files\FABX` (la carpeta no se puede cambiar).
- **Después:**
  - el servicio FABX ya está en marcha y arranca con Windows;
  - el icono de la bandeja (una X verde) aparece al iniciar sesión. **Doble clic en él** abre la ventana de FABX; también la abre "FABX" en el menú Inicio y la casilla "Abrir FABX ahora" al terminar la instalación;
  - **protege desde el primer minuto:** un programa sin firma (o un intérprete como PowerShell) que abre un cebo, tus contraseñas, cookies o sesiones, o maneja tu navegador, se congela al instante y te pregunta qué hacer. Un programa firmado que lo hace solo te avisa;
  - instalar y usar tus programas no cambia nada: FABX no congela instaladores ni deja a nadie sin internet por precaución.
- Windows Defender sigue activo. FABX no lo toca.
- **Para actualizar** (desde la 0.6.0): cuando haya una versión nueva te sale un aviso. Pulsa **Actualizar** y acepta el aviso de Windows: FABX la descarga, comprueba que es la publicada y la instala. Tus aprobaciones, el historial y los cebos se conservan. Para no recibir avisos: en la ventana de FABX, "Ajustes". Si tienes la 0.5.1 o una anterior, instala el `.msi` nuevo encima, una sola vez.

## Probar con el ladrón falso

**ES**
- Descarga `FABX-FakeStealer-0.7.1.zip` y descomprímelo en una carpeta tuya (por ejemplo, Descargas).
- Ejecuta `FABX.FakeStealer.exe`. Hace lo que haría un ladrón, pero sin hacer daño, y te cuenta qué pasó en cada capa:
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

**ES** — Medido en la máquina de GitHub (4 núcleos), con FABX instalado, durante tres minutos en reposo:
- servicio: 0,42 s, 0,64 s y 0,58 s de CPU en cada minuto, mientras arrancaban 4, 77 y 7 programas: en el minuto que más, el 0,27 % de esa máquina;
- memoria: 38 MB el servicio + 26 MB la bandeja = 64 MB;
- con carga: abriendo 79.000 archivos por segundo, FABX vio las 200 aperturas vigiladas de 200, con 13 ms de retraso normal y 91 ms el peor.

El coste depende de lo que hace el PC: FABX ve el nombre de cada archivo que se abre (sin leerlo) y solo examina a fondo a quien toca algo vigilado. No hay escaneos en segundo plano.

---

**EN**

## Install

- **You need:** Windows 11 22H2 or later and .NET Framework 4.8.1 (it comes with Windows 11 22H2). If Smart App Control is **on**, Windows would block FABX (it is not signed): the installer says so and does not install. FABX never asks you to turn it off.
- **Download** from the Releases page the `.msi` for your language (`FABX-0.7.1-x64-en.msi` or `-es.msi`) and `SHA256SUMS.txt`.
- **Check the file.** In PowerShell: `Get-FileHash .\FABX-0.7.1-x64-en.msi -Algorithm SHA256`. The result must equal the one in `SHA256SUMS.txt`. If it does not, do not open the file.
- **Double-click** the `.msi`. Windows will say "Windows protected your PC" because FABX is not signed. Only if the hash matches: **More info**, then **Run anyway**. (On a Spanish Windows the text is "Windows protegió su PC", "Más información", "Ejecutar de todas formas".)
- **Accept the Windows prompt (UAC).** It installs into `C:\Program Files\FABX` (the folder cannot be changed).
- **Afterwards:**
  - the FABX service is running and starts with Windows;
  - the tray icon (a green X) appears at sign-in. **Double-click it** to open the FABX window; "FABX" in the Start menu and the "Open FABX now" box at the end of setup open it too;
  - **it protects from the first minute:** an unsigned program (or an interpreter such as PowerShell) that opens a decoy, your passwords, cookies or sessions, or drives your browser, is frozen at once and FABX asks you what to do. A signed program doing it only gets you a warning;
  - installing and using your programs changes nothing: FABX does not freeze installers or cut anything off the internet as a precaution.
- Windows Defender stays on. FABX does not touch it.
- **To update** (since 0.6.0): when there is a new version you get a notice. Press **Update** and accept the Windows prompt: FABX downloads it, checks that it is the published one and installs it. Your approvals, history and decoys are kept. To get no notices: in the FABX window, "Settings". If you have 0.5.1 or earlier, install the new `.msi` over it, just once.

## Try it with the fake stealer

- Download `FABX-FakeStealer-0.7.1.zip` and unzip it into a folder of yours (for example Downloads).
- Run `FABX.FakeStealer.exe`. It does what a stealer would, harmlessly, and tells you, in the language of your Windows, what happened in each layer:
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

Measured on GitHub's machine (4 cores), with FABX installed, over three idle minutes:
- service: 0.42 s, 0.64 s and 0.58 s of CPU in each minute, while 4, 77 and 7 programs started: in the busiest minute, 0.27 % of that machine;
- memory: 38 MB the service + 26 MB the tray = 64 MB;
- under load: with 79,000 files opened per second, FABX saw all 200 of the 200 watched opens, with a usual delay of 13 ms and 91 ms at worst.

The cost depends on what the PC is doing: FABX sees the name of every file that is opened (without reading it) and only looks closely at whoever touches something guarded. There are no background scans.

Licencia / License: MIT.
