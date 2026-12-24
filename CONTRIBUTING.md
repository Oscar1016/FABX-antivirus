# Contribuir / Contributing

**ES**

Gracias por querer mejorar FABX. Antes de cambiar nada:

- **El diseño manda:** [docs/diseno.md](docs/diseno.md) explica qué hace FABX y por qué, y [docs/amenazas.md](docs/amenazas.md) qué cubre y qué no. Un cambio que lo contradiga se discute primero en un *issue*.
- **Principio desde la 0.3.0:** FABX no se mete en lo que el usuario instala ni en lo que ejecuta; solo actúa cuando algo toca sus secretos o maneja su navegador para robar cookies. No se aceptan bloqueos "por precaución".
- **Reglas del producto:** no hace ninguna conexión de red; solo dependencias oficiales de Microsoft; nada de ofuscar, empaquetar, inyectar en otros procesos, lanzar PowerShell, claves `Run` ni tocar Defender; nunca toca datos reales del usuario en las pruebas.
- **Compilar y probar:** los comandos están en [CLAUDE.md](CLAUDE.md) (sirven igual para personas que para una IA). Las pruebas que necesitan administrador y las de instalar de verdad se ejecutan en GitHub Actions, en una máquina desechable; no las ejecutes en tu PC sin saber lo que hacen.
- **Código e identificadores en inglés; documentación en español** (el README, en español e inglés). Textos de la interfaz en los dos idiomas.
- **Commits pequeños**, uno por cambio, y un *pull request* contra `main` con las pruebas en verde.
- **Fallos de seguridad:** nunca en un *issue* público; mira [SECURITY.md](SECURITY.md).

---

**EN**

Thanks for wanting to improve FABX. Before changing anything:

- **The design rules:** [docs/diseno.md](docs/diseno.md) explains what FABX does and why, and [docs/amenazas.md](docs/amenazas.md) what it covers and what it does not (both in Spanish). A change that contradicts them is discussed in an issue first.
- **Principle since 0.3.0:** FABX stays out of what the user installs and runs; it only acts when something touches their secrets or drives their browser to steal cookies. "Precautionary" blocking is not accepted.
- **Product rules:** no network connections except the tray asking GitHub for the latest version and downloading it when the user says so (design §5.8); the service and the elevated helper never connect; only official Microsoft dependencies; no obfuscation, packing, injection into other processes, PowerShell, `Run` keys or touching Defender; tests never touch the user's real data.
- **Build and test:** the commands are in [CLAUDE.md](CLAUDE.md) (they work for people as well as for an AI). The tests that need administrator rights and the real install tests run on GitHub Actions, on a throw-away machine; do not run them on your PC unless you know what they do.
- **Code and identifiers in English; documentation in Spanish** (the README in Spanish and English). UI texts in both languages.
- **Small commits**, one per change, and a pull request against `main` with the tests green.
- **Security flaws:** never in a public issue; see [SECURITY.md](SECURITY.md).
