#!/bin/bash
# Reproduces outputs.txt of ADR 0032: the three NCNN provider prototypes interpolate one synthetic frame
# pair through one synthetic RIFE-shaped network on linux x86-64, and their outputs are compared.
#   bash docs/adr/evidence/0032/run.sh <work dir> > docs/adr/evidence/0032/outputs.txt
# MEDIADROID names a clone of Hawkynt/MediaDroid holding the pinned commit (option 1 compiles its files);
# LAVAPIPE_ICD, when set, names a Vulkan ICD manifest of Mesa's lavapipe for the optional GPU run.
# Needs curl, unzip, g++, python3 and cargo.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mkdir -p "$1" && cd "$1" && pwd)
pin=7f8b6b995cbe54a6afb290a900748393bf01e272
release=20261020
digest=0e364326f6b6e225f1d1886e2127898c9d3383811a894e2680d156f589fe2641
cd "$work"
if [ ! -d ncnn-$release-ubuntu-2204 ]; then
  curl -fsSL -o ncnn.zip https://github.com/Tencent/ncnn/releases/download/$release/ncnn-$release-ubuntu-2204.zip
  echo "$digest  ncnn.zip" | sha256sum -c - >&2
  unzip -q ncnn.zip
fi
nc=$work/ncnn-$release-ubuntu-2204
libs="-L$nc/lib -lncnn -lglslang -lSPIRV -lMachineIndependent -lOSDependent -lGenericCodeGen -lglslang-default-resource-limits -lpthread -ldl"
mkdir -p model frames out option1/mediadroid option2
python3 -I "$here/make_inputs.py" "$work"
cp "$here/ply_ncnn.h" "$work/"
for f in networks.cpp networks.h pair_networks.cpp warp_layer.cpp warp_layer.h shaders.cpp shaders.h dain_layers.cpp dain_layers.h; do
  git -C "$MEDIADROID" show $pin:native/src/$f > option1/mediadroid/$f
done
git -C "$MEDIADROID" show $pin:stage/src/main/glsl/ncnn/warp.comp > option1/mediadroid/warp.comp
cp "$here/option1/shim.cpp" option1/; cp "$here/option2/shim.cpp" option2/
build() { local o=$1; shift; local s=$(date +%s.%N)
  g++ -std=c++17 -O2 -fPIC -shared -fopenmp -fvisibility=hidden -I"$nc/include/ncnn" -o libply_ncnn.so "$@" $libs -Wl,--no-undefined
  echo "option $o: shim built in $(printf %.1f "$(echo "$(date +%s.%N) - $s" | bc)") s, $(stat -c %s libply_ncnn.so) bytes"; }
(cd option1 && build 1 shim.cpp mediadroid/networks.cpp mediadroid/pair_networks.cpp mediadroid/warp_layer.cpp mediadroid/shaders.cpp mediadroid/dain_layers.cpp)
(cd option2 && build 2 shim.cpp)
cp -r "$here/rust-shim" "$here/option3" "$here/frames.rs" "$work/"
for o in 1 2; do
  (cd rust-shim && PLY_SHIM_DIR=$work/option$o CARGO_TARGET_DIR=target$o cargo build --release -q)
  rust-shim/target$o/release/ply-ncnn-shim-driver model frames/frame0.ppm frames/frame1.ppm out/option$o.ppm
done
s=$(date +%s.%N)
(cd option3 && NCNN_LIB_DIR=$nc/lib cargo build --release -q)
echo "option 3: crate built in $(printf %.1f "$(echo "$(date +%s.%N) - $s" | bc)") s, $(stat -c %s option3/target/release/ply-ncnn-capi-driver) bytes"
option3/target/release/ply-ncnn-capi-driver model frames/frame0.ppm frames/frame1.ppm out/option3.ppm
(cd out && sha256sum option1.ppm option2.ppm option3.ppm)
if [ -n "${LAVAPIPE_ICD:-}" ]; then
  VK_DRIVER_FILES=$LAVAPIPE_ICD PLY_WARP_SHADER=$work/option1/mediadroid/warp.comp \
    rust-shim/target1/release/ply-ncnn-shim-driver model frames/frame0.ppm frames/frame1.ppm out/option1-lavapipe.ppm gpu 2>&1 | grep -E 'llvmpipe|gpu ready' | head -2
  (cd out && sha256sum option1-lavapipe.ppm)
  python3 -I -c "
import sys
def rd(p):
    d=open(p,'rb').read(); return d[d.index(b'255\n')+4:]
a,b=rd('$work/out/option1.ppm'),rd('$work/out/option1-lavapipe.ppm'); d=[abs(x-y) for x,y in zip(a,b)]
print('lavapipe against CPU: largest difference', max(d), 'in', sum(1 for x in d if x), 'of', len(d), 'bytes')"
fi
