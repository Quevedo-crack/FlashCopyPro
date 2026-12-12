#!/usr/bin/env bash
# Prepara en $W (por defecto /tmp/fcbuild) la DLL de Pegar x64 y los stubs/plugins NSIS amd64-unicode.
set -euo pipefail
W=${W:-/tmp/fcbuild}; HERE=$(cd "$(dirname "$0")" && pwd)
mkdir -p $W/nsis $W/libs
curl -fL --retry 2 -o $W/nsis.tar.bz2 https://downloads.sourceforge.net/project/nsis/NSIS%203/3.10/nsis-3.10-src.tar.bz2
W=$W python3 - <<'PY'
import tarfile, os
w = os.environ['W']
with tarfile.open(w + '/nsis.tar.bz2') as t: t.extractall(w + '/nsis', filter='data')
PY
ZL=$(nix build --no-link --print-out-paths nixpkgs#zlib | head -1)
Z=$(nix build --no-link --print-out-paths nixpkgs#zlib.dev | head -1)
MC=$(nix build --no-link --print-out-paths nixpkgs#pkgsCross.mingwW64.windows.mcfgthreads | head -1)
ln -sf "$ZL"/lib/* $W/libs/
ln -sf "$MC"/lib/* $W/libs/
nix shell nixpkgs#scons nixpkgs#pkgsCross.mingwW64.buildPackages.gcc nixpkgs#gcc -c bash -c "cd $W/nsis/nsis-3.10-src; scons -j2 TARGET_ARCH=amd64 XGCC_W32_PREFIX=x86_64-w64-mingw32- SKIPUTILS=all SKIPMISC=all SKIPDOC=all NSIS_CONFIG_CONST_DATA_PATH=no APPEND_CPPPATH=$Z/include APPEND_LIBPATH=$W/libs PREFIX=$W/nsis-inst install-stubs install-plugins > $W/scons.log 2>&1"
nix shell nixpkgs#pkgsCross.mingwW64.buildPackages.gcc -c x86_64-w64-mingw32-g++ -std=c++17 -O2 -s -shared -static -static-libgcc -static-libstdc++ "$HERE/FlashCopy/PasteExtension.cpp" -o $W/FlashCopyPaste.dll -lole32 -luuid -lshell32 -luser32 -L"$MC/lib"
N=$(nix build --no-link --print-out-paths nixpkgs#nsis | head -1)
cp -rL "$N/share/nsis" $W/nsisdata
chmod -R u+w $W/nsisdata
cp -r $W/nsis-inst/Stubs/* $W/nsisdata/Stubs/
mkdir -p $W/nsisdata/Plugins/amd64-unicode
cp $W/nsis-inst/Plugins/amd64-unicode/* $W/nsisdata/Plugins/amd64-unicode/
file $W/FlashCopyPaste.dll $W/nsisdata/Plugins/amd64-unicode/System.dll
