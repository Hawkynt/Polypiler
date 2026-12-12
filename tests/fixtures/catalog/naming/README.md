# Catalogue naming fixtures (#601)

- `catalog/index.json` - the seven entries `checksum.adler32`, `checksum.crc32`, `color.dithering.floyd-steinberg`,
  `color.dithering.bayer-8x8`, `file-formats.images.raster.windows-bmp.reader`,
  `file-formats.images.raster.windows-bmp.writer` and `file-formats.images.raster.qoi.reader`. Their sources and
  vectors are stand-ins: what the tests look at is the IDs.
- `spec/catalog/` - the spec documents of the same seven entries. `catalog build` makes exactly `catalog/index.json`
  from them; the scenario "The documents of the fixture build its committed index" checks that with `--check`.
- `collision/` - one more document, `color.dithering.bayer8x8`, which maps to the same C# name as
  `color.dithering.bayer-8x8`.
- `shadow/` - one more document, `checksum.crc32.table`, whose namespace is the ID `checksum.crc32`.

A build runs in a temporary tree: the licence policy, pin table, schema, language and type documents of
`tests/fixtures/catalog/store/tree-a`, then `spec/` of this folder, then `collision/` or `shadow/` laid over it.
