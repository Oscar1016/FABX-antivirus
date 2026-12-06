# FABX — Resultados de las pruebas de viabilidad

Fecha: 2026-12-06 · Equipo: Windows 11 Pro (26300), x64, 16 núcleos · Programa: `src/FABX.Spikes` (30 repeticiones por medición, ejecutado como administrador, solo con archivos temporales; la directiva de auditoría quedó como estaba: `None` antes y después).

## Mediciones

| Prueba | Resultado | p50 | p95 | máx |
|---|---|---|---|---|
| Auditoría: apertura → Windows registra el evento | 30/30 | 0,5 ms | 1,0 ms | 1,5 ms |
| Auditoría: apertura → FABX lo recibe (suscripción o lectura directa del registro) | 30/30 | **973 ms** | 981 ms | 982 ms |
| Oplock + auditoría: lector identificado mientras está retenido | 0/30 (esperando hasta 2 s) — **medición contaminada**, ver nota | — | — | — |
| ETW de procesos: proceso creado → FABX lo recibe | 30/30 | 46 ms | 77 ms | 77 ms |
| ETW de archivos: apertura → FABX la recibe con el PID correcto | 30/30 | **35 ms** | 67 ms | 69 ms |
| ETW de archivos: coste de vigilar todas las aperturas del PC (~580/s) | **0,09 % de CPU** | | | |
| Oplock + ETW de archivos: lector identificado y congelado mientras está retenido | **30/30** | 56 ms | 88 ms | 88 ms |
| Oplock + ETW de archivos: congelado **antes de leer un byte** | **30/30** | | | |
| Oplock: una apertura de solo lectura queda retenida hasta la decisión (test automático) | sí | | | |

Perfil falso dentro de `User Data` (Chrome y Edge, con una carpeta de datos temporal y en modo invisible): la carpeta `Account Data` con un `Login Data` falso quedó **intacta** tras arrancar el navegador con el perfil por defecto y con un segundo perfil; el navegador **no la añadió** a su lista de perfiles (`Local State`). Limitación: en modo invisible no se ve el selector de perfiles; falta mirarlo una vez con el navegador visible.

> **Nota (revisión de código):** en la prueba "oplock + auditoría", la propia apertura del vigilante de FABX también quedaba auditada y llegaba primero a la cola; la prueba no la descartaba, así que el 0/30 no demuestra que el evento del lector no se escriba durante la retención. Esa afirmación queda **sin verificar**. La prueba equivalente con ETW sí descarta el PID propio. La decisión de usar ETW no depende de ese dato: se basa en la latencia (~35 ms frente a ~980 ms) y en no tener que tocar la directiva de auditoría.

## Conclusiones para el diseño

1. **La auditoría de Windows no sirve como detector principal.** Windows registra el acceso al instante, pero el registro de seguridad no lo hace visible hasta ~1 s después. → Se sustituye por **ETW de archivos** (eventos de apertura del núcleo), que llega en ~35 ms con el PID, cuesta ~0,1 % de CPU y **no necesita cambiar la directiva de auditoría** (una modificación del sistema menos que deshacer al desinstalar).
2. **Capa 1 (cebos): se puede congelar al ladrón antes de que lea.** Con el oplock reteniendo la apertura y ETW identificando al lector en ~56 ms, el lector quedó congelado sin haber leído nada en 30 de 30 intentos.
3. **Capa 2 (archivos reales):** ETW identifica al lector en 35–70 ms tras abrir. Puede haber leído algo en ese tiempo, así que la capa 3 sigue siendo la garantía. Con la app dueña cerrada, el oplock sobre el archivo real es viable para retener también ahí (mejora opcional del diseño).
4. **Capa 3 (cuarentena de internet):** ETW de procesos avisa en 46 ms (p95 77 ms), suficiente para congelar al programa nuevo antes de que haya reunido y enviado datos.
5. **Perfil falso en navegadores:** sin indicios de que el navegador lo toque; se puede incluir, con una comprobación visual del selector de perfiles durante el periodo de aprendizaje antes de darlo por bueno.
6. El código de auditoría (`AuditPolicy`, `FileAuditRule`, `FileAccessWatcher`) queda en `FABX.Core` probado, pero el servicio no lo usará salvo como alternativa si ETW no estuviera disponible.
