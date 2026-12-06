---
name: haiku-repetitivo
description: >
  Úsala en el proyecto FABX (antivirus de señuelos C#/.NET, Windows 11) cuando
  una tarea sea repetitiva y sin decisiones de diseño: actualizar README,
  CHANGELOG o listas de rutas de cebos, el mismo cambio en muchos archivos,
  búsquedas amplias en el código, comprobaciones en lote, resumir salidas
  largas de compilación, tests o VirusTotal. Opus decide, sin que el usuario lo
  pida y también después de /clear, si delegar en un subagente Haiku compensa o
  lo hace él. Haiku solo ejecuta lo que Opus decide.
---

# Delegar lo repetitivo a Haiku (proyecto FABX)

Tú (Opus) decides qué hacer y revisas. Haiku hace el trabajo mecánico, que es barato.

## Decides tú si delegar

Delega solo si ahorra más de lo que cuesta explicar la tarea y el resultado queda igual de bien.

| Compensa | No compensa |
|---|---|
| README, CHANGELOG, notas de versión con los hechos que tú das | Decidir diseño, textos de cara al usuario con criterio |
| Añadir N rutas de cebo a una lista siguiendo un formato | Código con lógica: valora `sonnet-programar` |
| Buscar en todo el código (usos de una API, TODOs) | Pocas llamadas o poco texto: hazlo tú |
| Resumir logs largos de build, tests o informes de antivirus | |

## Lanzar

- Solo leer o buscar: `Agent` con `subagent_type: "Explore"`, `model: "haiku"`.
- Escribir o editar: `Agent` con `subagent_type: "general-purpose"`, `model: "haiku"`.

Haiku sigue instrucciones, no las adivina. El brief, corto, lleva:

- **Lista exacta** de archivos o pasos. Nada de "los que hagan falta".
- **Plantilla o ejemplo** del resultado si es un formato (una entrada anterior del CHANGELOG, una línea de la lista de cebos).
- **Reglas:** documentación en español; no tocar código C# salvo que la tarea sea exactamente eso; no borrar, mover ni renombrar archivos; sin contraseñas, tokens ni datos personales; no hacer commit ni push; nada que pida administrador.
- **Qué devolver,** corto: qué hizo, en qué archivos, lo que no pudo.

Varios Haiku en paralelo solo si tocan archivos distintos.

## Después (siempre)

Revisa una muestra (lee 1 o 2 archivos cambiados o repite una comprobación) antes de darlo por hecho. Si falla, `SendMessage` al mismo agente con la corrección.
