# FlashCopy Pro 1.9 — instalador v13

Aplicación gratuita de copia, movimiento, comprobación y eliminación de archivos para Windows 11 x64. Está escrita en C# con WinForms y .NET Framework 4.8; no necesita instalar ningún runtime .NET adicional en Windows 11.

## Funciones

- Copia secuencial o multihilo, con hasta cuatro archivos simultáneos. El multihilo está activado por defecto y se controla desde la barra superior.
- Verificación CRC32, MD5, SHA1, SHA256 o SHA512; pausa, salto, detención y reanudación de archivos parciales.
- Lista replegable a una vista reducida, botones para subir, bajar, llevar al principio o al final, y orden por ruta completa, destino, fecha o tamaño dentro de cada carpeta (las carpetas y subcarpetas conservan su estructura).
- Al añadir archivos desde Pegar, Enviar a, arrastre o los botones, permite elegir una lista existente o crear otra. La lista existente puede estar copiando, en pausa o sin iniciar. Si está empezada, conserva su operación y destino.
- Reordenación por botones, arrastre y tamaño también durante la copia y en pausa. Mover un archivo activo no reinicia su transferencia; los terminados no vuelven a copiarse.
- Si lo pendiente no cabe en la unidad de destino, avisa con lo que hace falta y lo libre y deja elegir: copiar lo que quepa, elegir otro destino o cancelar. Un archivo que no cabe (o de 4 GB o más en una unidad FAT32) queda como fallido con el motivo en su fila, sin restos en el destino.
- Las carpetas se crean a medida que se copian sus archivos; las vacías y las fechas de carpeta se aplican al final.
- Sustitución de Ctrl+V y del elemento **Pegar** del menú clásico del Explorador. No añade otro comando Pegar: la extensión nativa reutiliza el existente.
- Las opciones contextuales extra de Copiar/Mover/Comprobar son opcionales en el instalador.
- Progreso total en la barra de tareas y un icono con porcentaje por cada copia junto al reloj, incluidas las pausadas. Cada icono desaparece al terminar su copia; al terminar la última vuelve el icono normal. Doble clic en un porcentaje abre su lista. Windows puede agrupar los iconos en el área de iconos ocultos.
- **Enviar a**: las unidades y Documentos del menú «Enviar a» copian con FlashCopy al instante. Las entradas nativas de unidades se ocultan y la lista se actualiza al conectar o quitar unidades USB.
- Las copias de seguridad de Documentos quedan en `%AppData%\FlashCopy\SendToBackup`, nunca dentro de Enviar a. Al actualizar se limpian accesos propios obsoletos y las copias de seguridad antiguas, conservando los accesos de otros programas.

## Compilar en Windows

Requisitos: .NET SDK 8, un compilador MinGW-w64 x64 y NSIS 3.

Desde esta carpeta:

```bat
dotnet build FlashCopy\FlashCopy.csproj -c Release -o out
g++ -std=c++17 -O2 -shared -static -static-libgcc -static-libstdc++ FlashCopy\PasteExtension.cpp -o out\FlashCopyPaste.dll -lole32 -luuid -lshell32 -luser32
makensis -DX64_STUBS -DBUILD_DIR=out installer.nsi
```

El instalador queda en esta carpeta como `FlashCopyPro-Setup-x64.exe`.

Para que el propio instalador sea de 64 bits, NSIS necesita los stubs y plugins `amd64-unicode` (se compilan desde el código fuente de NSIS con `scons TARGET_ARCH=amd64`). Con ellos instalados se añade `-DX64_STUBS` a `makensis`. Sin esa opción el instalador es de 32 bits, pero el programa y la extensión instalados siguen siendo de 64 bits.

## Pruebas

`FlashCopy.Tests` crea archivos temporales reales y comprueba el contenido copiado, la verificación, el multihilo, el orden, las copias de seguridad de Enviar a, las listas disponibles y los porcentajes individuales. También añade archivos y reordena en pausa y con un archivo activo, y continúa una lista recién terminada sin repetir los anteriores. En Windows:

```bat
dotnet build FlashCopy.Tests\FlashCopy.Tests.csproj -c Release -o tests-out
tests-out\FlashCopy.Tests.exe
```

La versión 1.9 compila sin errores ni avisos y pasa estas pruebas bajo Mono. El instalador, la aplicación y la extensión se comprobaron como x64. La apariencia y la integración del menú y la bandeja todavía no se han comprobado en un Windows 11 real.

## Integración con el Explorador

`PasteExtension.cpp` implementa `IShellExtInit` e `IContextMenu` como DLL nativo x64. Busca el elemento Pegar ya creado por Windows, conserva su texto y estado, cambia su identificador y ejecuta `FlashCopy.exe /paste "carpeta"` cuando se elige. Windows 11 necesita el menú clásico para esta integración; el instalador la activa junto con la sustitución de Pegar. La aplicación se inicia en bandeja para interceptar también Ctrl+V.

## Privacidad

Las preferencias, el historial y los errores se guardan en `%AppData%\FlashCopy`. No se envían archivos ni rutas a ningún servicio externo.
