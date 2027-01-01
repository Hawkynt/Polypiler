#!/usr/bin/env bash
# Installs the LibreOffice release tooling/toolchains.lock pins (key libreoffice) from the Debian
# packages of The Document Foundation, and puts `soffice` on the PATH. Usage: install.sh <version>
#
# The mirrors come first: the archive server gave 0.3 MB/s where a mirror gave 4 MB/s, and the 221 MB
# took it 7 to 30 minutes, the whole time limit of the layer. The mirrors drop old releases, the archive
# keeps them all. The release has the bytes of its last candidate, so one checksum holds for both.
set -euo pipefail
version="$1"
sha256=e7cd3538e85818ff9dd9bb65386769fde927011242aace5a144989f4000dcabf # of 26.8.3.1; changes with the pinned version
release="${version%.*}"
mirror="${LIBREOFFICE_MIRROR:-https://download.documentfoundation.org/libreoffice/stable}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# fetch <url> <least bytes per second>: gives up on a transfer slower than that for 30 seconds.
fetch() {
  echo "fetching $1"
  curl --fail --location --retry 2 --retry-all-errors --connect-timeout 20 --speed-limit "$2" --speed-time 30 \
    --silent --show-error --output "$work/deb.tar.gz" "$1" \
    && echo "$sha256  $work/deb.tar.gz" | sha256sum --check --quiet
}

fetch "$mirror/$release/deb/x86_64/LibreOffice_${release}_Linux_x86-64_deb.tar.gz" 1000000 \
  || fetch "https://downloadarchive.documentfoundation.org/libreoffice/old/${version}/deb/x86_64/LibreOffice_${version}_Linux_x86-64_deb.tar.gz" 1000
tar -xzf "$work/deb.tar.gz" -C "$work"
sudo dpkg -i "$work"/LibreOffice_*_Linux_x86-64_deb/DEBS/*.deb > /dev/null
program="$(ls -d /opt/libreoffice*/program | head -n 1)"
sudo ln -sf "$program/soffice" /usr/local/bin/soffice
soffice --version
