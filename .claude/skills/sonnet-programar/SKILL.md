---
name: sonnet-programar
description: >
  Úsala en el proyecto FABX (antivirus de señuelos C#/.NET, Windows 11) cuando
  haya que escribir, editar, depurar o refactorizar código, tests, scripts de
  compilación o workflows de GitHub Actions. Opus decide, sin que el usuario lo
  pida y también después de /clear, si delegar en un subagente Sonnet compensa
  o lo hace él. Sonnet solo ejecuta lo que Opus decide.
---

# Delegar código a Sonnet (proyecto FABX)

Tú (Opus) entiendes el pedido, decides el diseño y revisas. Sonnet escribe, compila y prueba. No decide nada de diseño.

## Decides tú si delegar

Sirve para ahorrar tokens sin perder calidad. Delega solo si ahorra más de lo que cuesta explicar la tarea y el resultado queda igual de bien.

| Compensa | No compensa |
|---|---|
| Un módulo o clase nueva, cambios en varios archivos | Cambios de pocas líneas ya decididos |
| Depurar con muchas pruebas (tú das la hipótesis) | Código muy ligado a lo que estás pensando ahora |
| Escribir tests, workflows de CI, scripts de build | Cuando el contexto a pasar es más largo que el trabajo |
| Código de seguridad delicado *ya diseñado por ti* | Decidir cómo detectar, congelar o qué permisos usar |

## Lanzar

`Agent` con `subagent_type: "general-purpose"`, `model: "sonnet"` y una `description` corta. El brief, corto, lleva:

- **Objetivo** y qué significa "hecho" (compila, tests en verde, qué comportamiento).
- **Dónde:** archivos y clases exactos; lo que ya sabes del código.
- **Qué hacer y qué no:** el diseño decidido, sin elecciones abiertas.
- **Reglas del proyecto** (copia solo las que toquen):
  - Diseño y decisiones: `docs/diseno.md`. No contradecirlo.
  - Compilar y probar con los comandos de `CLAUDE.md` del proyecto.
  - Que ningún antivirus lo confunda con malware: nada de ofuscar, empaquetar (UPX, etc.), inyectar código en otros procesos, lanzar PowerShell oculto, escribir en claves `Run` del registro, descargar y ejecutar código, ni tocar Defender. Usar APIs documentadas de Windows y metadatos de versión completos.
  - Nunca tocar datos reales del usuario: perfiles reales de navegadores, Discord, carteras. Los cebos van solo en rutas falsas.
  - Nada que pida administrador, cambie la directiva de auditoría, instale servicios o tareas en el PC real sin que Opus lo diga: para probar, usar los tests y el "ladrón falso" del proyecto.
  - Nunca ejecutar malware real ni descargar muestras.
  - No hacer commit ni push.
- **Qué devolver,** corto: qué archivos cambió, si compila, qué tests pasó o fallaron, dudas. No el código entero.

## Paralelo

Varios Sonnet a la vez solo si tocan archivos distintos. Nunca dos en el mismo archivo.

## Después (siempre)

1. Revisa tú, barato: lee el trozo cambiado y vuelve a compilar o pasar los tests. No te fíes solo del informe.
2. Mal o a medias: `SendMessage` al mismo agente con la corrección, no uno nuevo.
3. Bien: si hay que actualizar documentación o listas, valora `haiku-repetitivo`.
