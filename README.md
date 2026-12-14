# FABX — Fake Antivirus Blocker by Xia

> **En construcción: todavía no funciona, no lo instales.** · **Under construction: it does not work yet, do not install it.**

**ES** — FABX es un bloqueador gratuito y de código abierto contra los programas que roban contraseñas, cookies, sesiones de Roblox y Discord y carteras de cripto en Windows 11. Pone cebos falsos donde buscan estos ladrones, vigila tus archivos reales y deja sin internet a los programas nuevos sin firmar, para que no puedan enviar nada. No sustituye a Windows Defender: úsalo junto a él.

**EN** — FABX is a free, open-source blocker for Windows 11 against infostealers that grab passwords, cookies, Roblox and Discord sessions and crypto wallets. It plants decoys where stealers look, guards your real secret files, and cuts internet access for new unsigned programs so they cannot send anything out. It does not replace Windows Defender: use it alongside it.

## Estado / Status

**ES** — Hecho:
- pruebas de viabilidad: ETW + oplocks congelan al ladrón antes de que lea un byte del cebo (30/30);
- el motor como servicio de Windows: reglas de decisión, estado, historial y modo consola;
- las tres capas de verdad:
  - cebos que FABX planta solo donde no está la aplicación real, y que retira cuando aparece;
  - sin internet con el firewall de Windows para los programas nuevos sin firmar;
  - navegadores lanzados para robar cookies, congelados junto con quien los lanzó;
  - archivos reales retenidos mientras su aplicación está cerrada;
  - autocomprobación cada 5 minutos;
- la bandeja y las aprobaciones (Plan 4):
  - icono de bandeja con avisos al momento, ventanas con los botones del diseño e historial;
  - lo que bloquea (cerrar, mantener bloqueado) se hace con un clic; lo que deja pasar ("Es mío", "Confío", "Permitir internet") pide el aviso de Windows (UAC) y una ventana de confirmación que ningún programa puede pulsar;
  - cerrar un programa y poner su archivo en cuarentena, aprobaciones que se pueden quitar, y propuesta de activar el congelado al acabar el aprendizaje;
  - textos en español e inglés, tema claro y oscuro;
- un ladrón falso inofensivo para probarlo.

Falta: el instalador y la primera versión (Plan 5).

**EN** — Done:
- feasibility tests: ETW + oplocks freeze the stealer before it reads a byte of the decoy (30/30);
- the engine as a Windows service: decision rules, state, history and console mode;
- the three layers for real:
  - decoys FABX plants only where the real app is missing, and retires when it appears;
  - no internet through the Windows Firewall for new unsigned programs;
  - browsers launched to steal cookies, frozen together with whatever launched them;
  - real files held while their app is closed;
  - a self-check every 5 minutes;
- the tray and approvals (Plan 4):
  - a tray icon with instant alerts, windows with the buttons from the design, and a history;
  - what blocks (close, keep blocked) takes one click; what lets something through ("It is mine", "I trust it", "Allow internet") asks for the Windows prompt (UAC) and a confirmation window no program can click;
  - closing a program and quarantining its file, approvals that can be removed, and a proposal to turn freezing on when learning ends;
  - texts in Spanish and English, light and dark theme;
- a harmless fake stealer to test it.

Still to do: the installer and the first release (Plan 5).

Licencia / License: MIT.
