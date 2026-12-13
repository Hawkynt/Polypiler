# SPDX-License-Identifier: LGPL-3.0-or-later
# Reference implementation of Fletcher-16 for the reference-run extractor of catalog import (#600):
# python fletcher16_ref.py <input hex> prints the checksum as four hex digits, the second sum first.
# Written from J. G. Fletcher, "An Arithmetic Checksum for Serial Transmissions", IEEE Trans. Commun. 30(1), 1982;
# the worked example "abcde" -> C8F0 reproduces.
import sys

low = high = 0
for byte in bytes.fromhex(sys.argv[1]):
    low = (low + byte) % 255
    high = (high + low) % 255
print('%04X' % ((high << 8) | low))
