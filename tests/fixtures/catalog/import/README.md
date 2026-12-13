# Catalogue import fixtures

The fixtures of `polypiler-tooling catalog import` (#600, [docs/catalog/import.md](../../../../docs/catalog/import.md)).
All of them are hand-written for these tests; the Cipher file `adler.js` is referenced at its pin and never copied.

| File | What it is |
| --- | --- |
| `demo.yaml` | The family `demo` (also `tooling/catalog/families/demo.yaml`): Fletcher-16 of this repository with one published value and three of the reference implementation. |
| `cipher-adler.yaml` | Adler-32 of `Hawkynt/Hawkynt.github.io` at its pin: five embedded test cases and one value of RFC 1950. |
| `only-upstream.yaml` | The same entry with only its upstream test cases and `status: normative`: `PLY0909`. |
| `take-source-reference-only.yaml` | Asks for the source of `src/reference_only.c` (GPL-2.0-only, reference-only): `PLY0904`. |
| `collision.yaml` | A second family defining `demo.checksum.fletcher16` with `merge: none`: `PLY0905`. |
| `no-tests.yaml` | `XorSum-0` of `tests/fixtures/infra/cipher-mini`, registered without test cases: `PLY0903 … returned no vector`. |
| `src/fletcher16.cs` | Fletcher-16 in C#, LGPL-3.0-or-later. |
| `fletcher16_ref.py` | The reference implementation the `reference-run` extractor runs; `abcde` gives `C8F0`, the worked example of Fletcher (1982). |
| `src/reference_only.c`, `src/gpl_sample.c` | An 8-bit sum under GPL-2.0-only (reference-only) and GPL-3.0-only (allowed, GPL-labelled). |
| `src/unlicensed.txt` | A file without any licence statement, undetermined in a tree without a licence file. |
