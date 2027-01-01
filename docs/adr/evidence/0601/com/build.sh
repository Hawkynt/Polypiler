#!/bin/sh
# Builds the prototype COM server and its client for x86-64 Windows with clang and lld-link: no
# Windows SDK, no CRT; the two import libraries are made from the .def files.
set -e
cd "$(dirname "$0")"
llvm-dlltool -m i386:x86-64 -d kernel32.def -l kernel32.lib
llvm-dlltool -m i386:x86-64 -d oleaut32.def -l oleaut32.lib
T="--target=x86_64-pc-windows-msvc -O2 -fno-stack-protector -ffreestanding -fno-builtin -Wall"
clang $T -c server.c -o server.obj
clang $T -c client.c -o client.obj
lld-link /dll /nodefaultlib /entry:_DllMainCRTStartup /out:calcsrv.dll server.obj kernel32.lib oleaut32.lib
lld-link /subsystem:console /nodefaultlib /entry:mainCRTStartup /out:client.exe client.obj kernel32.lib oleaut32.lib
