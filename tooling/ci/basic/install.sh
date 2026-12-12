#!/usr/bin/env bash
# Installs the toolchains of the BASIC/PB layer (tooling/ci/layers/basic.yaml) on a Linux runner, at the
# versions `polypiler-tooling ci env --layer basic` printed into <env file>, and puts one command per
# toolchain into <prefix>/bin, which the caller adds to PATH. The probe of tooling/toolchains.lock then
# decides whether each one is at its pin; nothing here checks a version.
#
#   pb-compiler  built with the .NET SDK from the pinned commit that `polypiler-tooling corpus import`
#                fetched into corpus/upstream/Hawkynt/PB-Compiler@<commit>/, never from a branch.
#                pbc has no version option of its own (`pbc --version` says "no source file",
#                docs/llvm/pb-emitter-audit.md, finding F11), so the command `pbc` is a wrapper that
#                answers --version with the commit it was built from and passes everything else on.
#   dosbox-x     the runner distribution's package: upstream publishes no Linux binaries, and the
#                Flathub build cannot start inside the runner's bubblewrap sandbox.
#   llvm         llvm-config, llvm-as and opt from the official release archive of the pinned version,
#                which checks the modules pbc emits.
#   vice         VICE built from the release source of the pinned version, which carries the ROM
#                images, with the headless user interface, and installed under /usr/local: the
#                distribution's package ships no ROMs, and the Flathub build cannot start inside the
#                sandbox. Commands: x64sc, x128, xvic, petcat, c1541. xvfb-run (the distribution's
#                xvfb, with xdpyinfo for the probe) is the display the runner starts the emulators under.
#   pcbasic      the PyPI release in a virtual environment at <cache>/pcbasic-<version>, the folder the
#                caller exports as PCBASIC_HOME.
#   cc65         ca65, ld65 and da65 built from the source archive of the release tag V<version>, the
#                independent assembler, linker and disassembler the MOS 6502 loaders and decoder are
#                compared with.
#   nasm         nasm and ndisasm built from the release source archive of the pinned version, the
#                independent assembler and disassembler the 8086 DOS COM emitter is compared with.
#   z88dk        z88dk-z80asm and z88dk-dis built from the source archive of release v2.5, the independent
#                assembler and disassembler the Z80 decoder is compared with. The assembler names no release,
#                only its build, which is the pin; so the release and the archive's SHA-256 are fixed here.
#
# llvm, the VICE build, the pcbasic environment and the cc65, nasm and z88dk builds are kept in <cache>, which the job
# restores and saves with actions/cache under a key of their versions; a filled cache is used as it is.
#
# Usage: install.sh <env file> <prefix> <cache>
set -euo pipefail

env_file=$1
prefix=$2
cache=$3
version() { sed -n "s/^$1=//p" "$env_file"; }

mkdir -p "$prefix/bin" "$cache"

# pb-compiler
pin=$(version pb-compiler)
checkout="corpus/upstream/Hawkynt/PB-Compiler@$pin"
commit=$(git -C "$checkout" rev-parse --verify "$pin^{commit}")
sources="$prefix/pb-compiler-src"
rm -rf "$sources" && mkdir -p "$sources"
git -C "$checkout" archive "$commit" | tar -x -C "$sources"
dotnet build "$sources/pbc/pbc.csproj" -c Release -o "$prefix/pb-compiler" -nologo -v q -clp:ErrorsOnly
dotnet=$(command -v dotnet)
# The wrapper lives beside pbc.dll and <prefix>/bin/pbc links to it: the bubblewrap sandbox hides the
# home directory, the runner's work folder with it, and shows only the folders of the command and of
# its link target.
cat > "$prefix/pb-compiler/pbc.sh" <<EOF
#!/bin/sh
# pbc of Hawkynt/PB-Compiler, built from commit $commit by tooling/ci/basic/install.sh.
if [ "\$#" -eq 1 ] && [ "\$1" = --version ]; then
  echo "pbc (Hawkynt/PB-Compiler $commit)"
  exit 0
fi
exec "$dotnet" "$prefix/pb-compiler/pbc.dll" "\$@"
EOF
chmod +x "$prefix/pb-compiler/pbc.sh"
ln -sfn "$prefix/pb-compiler/pbc.sh" "$prefix/bin/pbc"

# The distribution's packages: dosbox-x, the display of the VICE emulators, what VICE is built with,
# and the venv module of the runner's Python. A Flatpak application cannot start in the runner's
# bubblewrap sandbox: Flatpak's own bubblewrap is refused a nested user namespace there.
sudo apt-get update -qq
sudo apt-get install -y -qq dosbox-x xvfb x11-utils xa65 dos2unix bison flex libpng-dev zlib1g-dev python3-venv > /dev/null
ln -sfn "$(command -v dosbox-x)" "$prefix/bin/dosbox-x"
dpkg-query -W -f='dosbox-x ${Version}\n' dosbox-x

# llvm: three tools of the release archive. The archive is large; only these members are unpacked.
llvm=$(version llvm)
if [ ! -x "$cache/llvm-$llvm/bin/opt" ]; then
  name="LLVM-$llvm-Linux-X64"
  curl -fsSL --retry 3 -o "$prefix/llvm.tar.xz" "https://github.com/llvm/llvm-project/releases/download/llvmorg-$llvm/$name.tar.xz"
  mkdir -p "$cache/llvm-$llvm"
  tar -xJf "$prefix/llvm.tar.xz" -C "$cache/llvm-$llvm" --strip-components 1 "$name/bin/llvm-config" "$name/bin/llvm-as" "$name/bin/opt"
  rm "$prefix/llvm.tar.xz"
fi
for tool in llvm-config llvm-as opt; do
  if ldd "$cache/llvm-$llvm/bin/$tool" 2>/dev/null | grep 'not found'; then
    echo "$tool needs a library the archive's three tools do not bring" >&2
    exit 1
  fi
  ln -sfn "$cache/llvm-$llvm/bin/$tool" "$prefix/bin/$tool"
done

# vice: built once per version into <cache>/vice-<version>-<build>, then copied to /usr/local, where
# the emulators look for their ROM images. VICE 3.10's log_helper (src/log.c) strips the colours of
# a message only when it logs to a file or does not colourize, yet hands the stripped text to
# standard output whenever that is no terminal: with no log file, as on a runner, every message
# then passes NULL to strlen and the emulator dies at its first log line (SIGSEGV in log_archdep).
# The build strips them always; <build> names that change, so a cache of an unpatched build is not
# used. The build is also pinned to the x86-64-v2 baseline: GitHub's runners differ in CPU, and a
# cache built where the compiler picked newer instructions died with SIGILL ("Illegal instruction")
# on an older runner that restored it.
vice=$(version vice)
build_id=logfix1-x86-64-v2
vice_root="$cache/vice-$vice-$build_id"
if [ ! -x "$vice_root/usr/local/bin/x64sc" ]; then
  build="$prefix/vice-src"
  rm -rf "$build" && mkdir -p "$build"
  curl -fsSL --retry 3 -o "$prefix/vice.tar.gz" "https://sourceforge.net/projects/vice-emu/files/releases/vice-$vice.tar.gz/download"
  tar -xzf "$prefix/vice.tar.gz" -C "$build" --strip-components 1
  rm "$prefix/vice.tar.gz"
  sed -i 's/^    if ((log_to_file) || (!log_colorize)) {$/    if (1) {/' "$build/src/log.c"
  grep -q '^    if (1) {$' "$build/src/log.c"
  (cd "$build" \
    && CFLAGS="-O2 -march=x86-64-v2 -mtune=generic" CXXFLAGS="-O2 -march=x86-64-v2 -mtune=generic" ./configure --prefix=/usr/local --enable-headlessui --disable-pdf-docs --disable-html-docs --without-pulse --without-alsa --without-oss --without-libcurl > configure.log \
    && make -j"$(nproc)" > make.log \
    && make install DESTDIR="$vice_root" > install.log)
  rm -rf "$build"
fi
sudo cp -a "$vice_root/usr/local/." /usr/local/

# pcbasic: installed once per version into <cache>/pcbasic-<version>. The install from PyPI alone has
# taken 18 minutes on a runner (#1816). A cached environment that no longer starts - its Python
# replaced by an update of the runner image, say - is made again rather than used broken.
pcbasic=$(version pcbasic)
pcbasic_root="$cache/pcbasic-$pcbasic"
if ! "$pcbasic_root/bin/pcbasic" --version > /dev/null 2>&1; then
  rm -rf "$pcbasic_root"
  python3 -m venv "$pcbasic_root"
  "$pcbasic_root/bin/pip" install --quiet --disable-pip-version-check "pcbasic==$pcbasic"
fi
ln -sfn "$pcbasic_root/bin/pcbasic" "$prefix/bin/pcbasic"

# cc65: ca65, ld65 and da65 only, built once per version into <cache>/cc65-<version>-<build>, at the same
# x86-64-v2 baseline as VICE. CFLAGS goes through the environment: the Makefile adds its include
# folders to it, which a CFLAGS on the make command line would replace.
cc65=$(version cc65)
cc65_root="$cache/cc65-$cc65-x86-64-v2"
if [ ! -x "$cc65_root/bin/da65" ]; then
  build="$prefix/cc65-src"
  rm -rf "$build" && mkdir -p "$build"
  curl -fsSL --retry 3 -o "$prefix/cc65.tar.gz" "https://github.com/cc65/cc65/archive/refs/tags/V$cc65.tar.gz"
  tar -xzf "$prefix/cc65.tar.gz" -C "$build" --strip-components 1
  rm "$prefix/cc65.tar.gz"
  (cd "$build" && CFLAGS="-march=x86-64-v2 -mtune=generic" make -C src -j"$(nproc)" ca65 ld65 da65 > make.log)
  mkdir -p "$cc65_root/bin"
  cp "$build/bin/ca65" "$build/bin/ld65" "$build/bin/da65" "$cc65_root/bin/"
  rm -rf "$build"
fi
ln -sfn "$cc65_root/bin/ca65" "$prefix/bin/ca65"
ln -sfn "$cc65_root/bin/ld65" "$prefix/bin/ld65"
ln -sfn "$cc65_root/bin/da65" "$prefix/bin/da65"

# nasm: nasm and ndisasm only, built once per version into <cache>/nasm-<version>.
nasm=$(version nasm)
nasm_root="$cache/nasm-$nasm"
if [ ! -x "$nasm_root/bin/ndisasm" ]; then
  build="$prefix/nasm-src"
  rm -rf "$build" && mkdir -p "$build"
  curl -fsSL --retry 3 -o "$prefix/nasm.tar.xz" "https://www.nasm.us/pub/nasm/releasebuilds/$nasm/nasm-$nasm.tar.xz"
  tar -xJf "$prefix/nasm.tar.xz" -C "$build" --strip-components 1
  rm "$prefix/nasm.tar.xz"
  (cd "$build" && ./configure --prefix="$nasm_root" > /dev/null && make -j"$(nproc)" nasm ndisasm > /dev/null)
  mkdir -p "$nasm_root/bin"
  cp "$build/nasm" "$build/ndisasm" "$nasm_root/bin/"
fi
ln -sfn "$nasm_root/bin/nasm" "$prefix/bin/nasm"
ln -sfn "$nasm_root/bin/ndisasm" "$prefix/bin/ndisasm"

# z88dk: z88dk-z80asm and z88dk-dis only, built once per build into <cache>/z88dk-<build>. The top-level
# Makefile writes src/config.h, which both programs include.
z88dk=$(version z88dk)
z88dk_release=2.5
z88dk_sha256=2f82eb4f71d27528f3b1902046bac2f77e7326b4a2d836febe284d32a4ec31f9
z88dk_root="$cache/z88dk-$z88dk"
if [ ! -x "$z88dk_root/bin/z88dk-dis" ]; then
  build="$prefix/z88dk-src"
  rm -rf "$build" && mkdir -p "$build"
  curl -fsSL --retry 3 -o "$prefix/z88dk.tgz" "https://github.com/z88dk/z88dk/releases/download/v$z88dk_release/z88dk-src-$z88dk_release.tgz"
  echo "$z88dk_sha256  $prefix/z88dk.tgz" | sha256sum -c - > /dev/null
  tar -xzf "$prefix/z88dk.tgz" -C "$build" --strip-components 1
  rm "$prefix/z88dk.tgz"
  (cd "$build" && make src/config.h > /dev/null && make -C src/z80asm -j"$(nproc)" z88dk-z80asm > /dev/null && make -C src/ticks -j"$(nproc)" z88dk-dis > /dev/null)
  mkdir -p "$z88dk_root/bin"
  cp "$build/src/z80asm/z88dk-z80asm" "$build/src/ticks/z88dk-dis" "$z88dk_root/bin/"
  rm -rf "$build"
fi
ln -sfn "$z88dk_root/bin/z88dk-z80asm" "$prefix/bin/z88dk-z80asm"
ln -sfn "$z88dk_root/bin/z88dk-dis" "$prefix/bin/z88dk-dis"
