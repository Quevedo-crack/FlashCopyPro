# FlashCopy Pro 1.2

Aplicación gratuita de copia, movimiento, comprobación y eliminación de archivos para Windows 11 x64. Está escrita en C# con WinForms y .NET Framework 4.8; no necesita instalar ningún runtime .NET adicional en Windows 11.

## Funciones

- Copia secuencial o multihilo, con hasta cuatro archivos simultáneos. El multihilo está activado por defecto y se controla desde la barra superior.
- Verificación CRC32, MD5, SHA1, SHA256 o SHA512; pausa, salto, detención y reanudación de archivos parciales.
- Lista ocultable, reordenación manual y orden por ruta completa, tamaño, destino o fecha de modificación.
- Sustitución de Ctrl+V y del elemento **Pegar** del menú clásico del Explorador. No añade otro comando Pegar: la extensión nativa reutiliza el existente.
- Las opciones contextuales extra de Copiar/Mover/Comprobar son opcionales en el instalador.
- Progreso en la barra de tareas y en el icono de bandeja.

## Compilar en Windows

Requisitos: .NET SDK 8, un compilador MinGW-w64 x64 y NSIS 3.

Desde esta carpeta:

```bat
dotnet build FlashCopy\FlashCopy.csproj -c Release -o out
g++ -std=c++17 -O2 -shared -static -static-libgcc -static-libstdc++ FlashCopy\PasteExtension.cpp -o out\FlashCopyPaste.dll -lole32 -luuid -lshell32 -luser32
cd FlashCopy
makensis -DBUILD_DIR=..\out ..\installer.nsi
```

El instalador queda en esta carpeta como `FlashCopyPro-Setup-x64.exe`.

## Pruebas

`FlashCopy.Tests` crea archivos temporales reales y comprueba el contenido copiado, la verificación, el multihilo y los cuatro criterios de orden. En Windows:

```bat
dotnet build FlashCopy.Tests\FlashCopy.Tests.csproj -c Release -o tests-out
tests-out\FlashCopy.Tests.exe
```

## Integración con el Explorador

`PasteExtension.cpp` implementa `IShellExtInit` e `IContextMenu` como DLL nativo x64. Busca el elemento Pegar ya creado por Windows, conserva su texto y estado, cambia su identificador y ejecuta `FlashCopy.exe /paste "carpeta"` cuando se elige. Windows 11 necesita el menú clásico para esta integración; el instalador la activa junto con la sustitución de Pegar. La aplicación se inicia en bandeja para interceptar también Ctrl+V.

## Privacidad

Las preferencias, el historial y los errores se guardan en `%AppData%\FlashCopy`. No se envían archivos ni rutas a ningún servicio externo.
