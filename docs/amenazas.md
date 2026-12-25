# Modelo de amenazas de FABX

Qué protege FABX, de quién, cómo, y **qué no cubre**. El diseño detallado está en [diseno.md](diseno.md); este documento es el resumen honesto para quien quiera saber hasta dónde llega.

## Qué protege

- **Contraseñas, cookies y sesiones** de los navegadores (Chrome, Edge, Brave, Opera, Vivaldi, Firefox), y las sesiones de Discord, Roblox, Telegram y Steam.
- **Carteras de cripto** (Exodus, Electrum, Atomic y otras de la configuración).
- Frente a **ladrones de información** (*infostealers*) que se ejecutan con los permisos del usuario, sin ser administradores.

## Cómo lo hace

1. **Cebos:** archivos falsos donde buscan los ladrones. Quien los abre y no es la aplicación real queda al descubierto.
2. **Guardia de archivos reales:** vigila quién abre los archivos secretos de cada aplicación; mientras la aplicación está cerrada, los retiene con un *oplock* para que nadie lea antes de que FABX decida. Da igual cómo se escriba la ruta (nombres cortos, enlaces, `archivo::$DATA`…): hay una prueba por cada forma conocida de abrir un archivo sin ser administrador.
3. **Navegadores manejados:** un navegador abierto con depuración remota u oculto (la técnica para sacar cookies) por un programa sospechoso.
4. **La respuesta**, desde el primer día: un programa **sospechoso** (sin firma válida, o un intérprete como PowerShell, cmd o Python) que hace cualquiera de lo anterior **se congela** antes de leer, **pierde internet** y salta un aviso delante de todo. Si es su propio programa en una carpeta del usuario, una regla del firewall le quita internet mientras siga congelado; si es un programa que comparte todo el PC (un navegador manejado, PowerShell), se cortan solo las conexiones de ese proceso, para no dejar sin internet a todas sus copias. Un programa firmado que no es un intérprete solo provoca un aviso.
5. **Nadie despierta a un congelado:** otro programa no puede descongelarlo mientras FABX está en marcha, y si lo intenta (lo que solo haría un ladrón preparado), FABX cierra al congelado y pone su archivo en cuarentena. Si el archivo no se puede mover, el programa sigue sin internet hasta que se borre, también después de reiniciar. FABX no sabe qué programa lo despertó. Los que siguen sin internet salen en la ventana ("Sin internet"), y si es un error se les puede devolver, con el aviso de Windows.
6. **Soltar a un congelado pide el aviso de Windows (UAC)** y una ventana de confirmación que ningún programa puede pulsar. Bloquear o cerrar no lo pide.

## Qué no cubre

- **Malware con permisos de administrador.** Puede parar el servicio, borrar sus reglas o desinstalarlo. Sin un controlador de kernel firmado no hay autoprotección posible. Esto incluye a un programa al que el usuario le acepta el aviso de UAC: en ese momento le da el control del PC.
- **Un ladrón firmado con un certificado robado** que no use un intérprete: solo provoca un aviso, no se congela.
- **Lo que no son contraseñas, cookies, sesiones ni carteras:** un programa que solo saca capturas de pantalla, documentos, el portapapeles o lo que se teclea no toca nada vigilado y FABX no lo para.
- **Una aplicación abierta suelta sus archivos.** Mientras Chrome (o Discord…) está en marcha, sus archivos no se retienen, porque la propia aplicación los usa. Si un ladrón los lee entonces, FABX lo ve por ETW y lo congela en unas decenas de milisegundos, antes de examinarlo (desde la 0.5.1, también si su archivo es enorme), y le quita internet. En ese rato puede haber leído algo; para que se lo lleve tendría que haberlo enviado ya, que en tan poco tiempo es difícil, pero no imposible. Lo que está instalado en una carpeta de administradores (`Archivos de programa`, Windows) se examina mientras sigue en marcha, salvo los intérpretes: un ladrón solo llega ahí con permisos de administrador.
- **Un ladrón que se mete dentro del navegador abierto** (inyecta código en él, lee su memoria o le copia un archivo que ya tiene abierto). No abre ningún archivo vigilado, así que FABX no lo ve. Sí ve la forma más común de robar cookies desde fuera: abrir el navegador con depuración remota u oculto.
- **Abrir los archivos a través de la red** (`\\localhost\C$\…`): los abre Windows en nombre del ladrón y FABX no sabe quién lo pidió. Esa puerta solo se abre con permisos de administrador, o si el usuario ha compartido la carpeta.
- **Una ventana de milisegundos.** ETW avisa con un pequeño retraso (unas decenas de milisegundos). Los cebos y los archivos retenidos no se pueden leer durante ese tiempo; lo demás, sí.
- **Un PC desbordado.** Si se abren tantos archivos a la vez que Windows no da abasto, descarta avisos, y uno podría ser el de un secreto. FABX no puede saber cuál era, pero desde la 0.7.1 lo anota en el historial. Los cebos y los archivos retenidos no dependen solo de esos avisos: quien los abre se queda esperando a que FABX decida, hasta que se agota el tiempo de espera.
- **Si a FABX se le corta la sesión de ETW,** no ve quién abre los archivos hasta que la rehace. Cortarla exige ser administrador. Desde la 0.7.1 la rehace en un segundo (antes, en la siguiente revisión, hasta 5 minutos después); si se la cortan una y otra vez, una vez por minuto.
- **Si FABX no está en marcha, no protege.** La ventana de FABX lo dice ("FABX no está en marcha") y el icono se pone gris.
- **Malware del mismo usuario que se meta en la bandeja** (`FABX.Tray.exe`): podría leer el estado y el historial (rutas de programas) y tomar las decisiones que bloquean (cerrar un programa congelado, quitar una aprobación), pero no las que dejan pasar algo: esas las confirma el ayudante elevado con su propia ventana y el aviso de UAC.
- **El historial se ve desde la bandeja de cualquier usuario del PC** (riesgo aceptado, §5.1 del diseño).
- **El riesgo de `COR_PROFILER`** con el ayudante de aprobaciones, documentado en el §5.1 del diseño.
- **La explicación de la alarma no es un análisis completo.** FABX lee qué palabras lleva dentro el programa congelado. Uno comprimido u oculto no enseña casi nada (FABX lo dice), y que algo esté escrito dentro no prueba que se use. FABX nunca decide con eso.
- **Los cebos se pueden llegar a reconocer.** El código es público. FABX elige al azar entre varias versiones de cada cebo y les pone fechas antiguas creíbles, pero un ladrón hecho a propósito contra FABX podría intentar distinguirlos. Los archivos reales siguen vigilados igual.

## La cadena de suministro

- **El instalador no está firmado todavía**, y Windows avisa con SmartScreen. Antes de abrirlo, comprueba su huella (`SHA256SUMS.txt`) y el certificado de origen de GitHub: `gh attestation verify <archivo> --repo Oscar1016/FABX-antivirus`. Así sabes que lo compiló GitHub a partir de este código.
- **FABX solo se conecta para una cosa:** preguntar a GitHub, una vez al día, cuál es la última versión, y descargarla si pulsas "Actualizar" (desde la 0.6.0). No envía ningún dato tuyo ni de tu PC, y se apaga en "Ajustes". Se conecta el icono, que no tiene permisos; el servicio nunca.
- **Nunca se actualiza solo:** hace falta que pulses el botón y aceptes el aviso de Windows. Antes de instalar comprueba que la descarga es exactamente la publicada y, desde la 0.7.0, que la lista de huellas lleva la **firma de FABX**, hecha con una clave que nunca ha estado en GitHub.
- **Si alguien roba la cuenta de GitHub del proyecto,** puede publicar una versión mala, pero los FABX instalados (desde la 0.7.0) no la instalarán: no tendrá la firma. Lo que no cubre: quien la descargue a mano, y quien además robe la clave.
- Solo usa dependencias oficiales de Microsoft.

## Cómo informar de un fallo de seguridad

Ver [SECURITY.md](../SECURITY.md).
