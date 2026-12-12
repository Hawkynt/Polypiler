# Catalogue names and selectors

Status: implemented ([#601](https://github.com/Hawkynt/Polypiler/issues/601)).

The catalogue is taken at two grains: a whole family (`file-formats.images`) or one piece
(`file-formats.images.raster.windows-bmp.reader`). A **selector** says which entries a name written by a user picks,
and **one published rule** turns a catalogue ID into the namespace, module or unit name of a target language, so the
import line is known before anything is generated. Both live in `Polypiler.Catalog`, folder `Naming/`.

## Selectors

```
selector = id | id ".*" | id ".**" | "*"
```

`id` is 1 to 8 segments of the [algorithm ID](model.md) grammar (a lower-case letter, then lower-case letters, digits
and `-`), at most 128 characters; unlike an algorithm ID it may have a single segment. Nothing is lower-cased or
trimmed: `A.b` is not a selector.

| Selector | Picks |
| --- | --- |
| `a.b.c` | the entry with exactly that ID if there is one (`SingleAlgorithm`); otherwise every entry below the namespace `a.b.c`, at any depth |
| `a.b.*` | the entries exactly one segment below `a.b` |
| `a.b.**` | every entry below `a.b`, at any depth |
| `*` | every entry |

Matching is by whole segments and ordinal: `checksum.crc` does not pick `checksum.crc32`. The selection is sorted by
ID; its `Namespace` is the longest category path all of its entries share, segment by segment (`file-formats.images`
selects three readers and writers whose shared path is `file-formats.images.raster`), empty when they share none. A
selector that picks no entry is an error in every form, `PLY0901`.

`Selector.TryParse` reads a selector and says why a text is not one; `SelectorResolver.Resolve(catalog, selector)`
returns the `Selection(Selector, Kind, Entries, Namespace)`.

## Mapping a catalogue ID to a target name

`TargetNameMapper.Map(id, language, root = "Hawkynt")` and `MapNamespace(categoryPath, language, root)` give a
`TargetName(Segments, Rendered)`. The rule:

1. The root comes first unless it is empty. A root is an ASCII letter followed by ASCII letters and digits.
2. Each segment is split at `-` into words. The words are cased and joined the language's way; a word that starts
   with a digit keeps its spelling (`bayer-8x8` is `Bayer8x8`).
3. A segment whose first word starts with a digit is prefixed with `N` (Pascal), `n` (lower) or `N` (upper): `3way` is
   `N3way`. Algorithm IDs cannot start a segment with a digit, so this applies to namespaces given to `MapNamespace`.
4. A rendered segment that is a reserved word of the language gets the suffix `_`. The words are those of
   [`spec/catalog/reserved-words.yaml`](../../spec/catalog/reserved-words.yaml), copied from each language's
   specification; Visual Basic, PHP and Delphi match them without case.
5. The segments are joined with the language's separator.

| Language | Word casing | Segment join | `file-formats.images.raster.windows-bmp.reader` |
| --- | --- | --- | --- |
| `csharp`, `visualbasic` | Pascal | `.` | `Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader` |
| `java`, `kotlin` | lower, words concatenated | `.` | `hawkynt.fileformats.images.raster.windowsbmp.reader` |
| `rust` | lower, words joined by `_` | `::` | `hawkynt::file_formats::images::raster::windows_bmp::reader` |
| `python` | lower, words joined by `_` | `.` | `hawkynt.file_formats.images.raster.windows_bmp.reader` |
| `perl`, `ruby` | Pascal | `::` | `Hawkynt::FileFormats::Images::Raster::WindowsBmp::Reader` |
| `php` | Pascal | `\` | `Hawkynt\FileFormats\Images\Raster\WindowsBmp\Reader` |
| `javascript`, `typescript` | lower, words joined by `-` | `/` under the scope `@hawkynt` | `@hawkynt/file-formats/images/raster/windows-bmp/reader` |
| `go` | lower, words concatenated | `/` | `hawkynt/fileformats/images/raster/windowsbmp/reader` |
| `c` | lower, words joined by `_` | `_` | `hawkynt_file_formats_images_raster_windows_bmp_reader` |
| `cpp` | lower, words joined by `_` | `::` | `hawkynt::file_formats::images::raster::windows_bmp::reader` |
| `delphi` | Pascal | `.` | `Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader` |
| `powerbasic`, `freebasic` | upper, words concatenated | `_` | `HAWKYNT_FILEFORMATS_IMAGES_RASTER_WINDOWSBMP_READER` |

A Rust crate name is the segments joined by `_` (`hawkynt_file_formats_images_raster_windows_bmp_reader`). In Pascal
casing the root keeps its own spelling after its first letter (`PolyCorp` stays `PolyCorp`); the lower and upper
casings change it like every other word.

Examples of the other steps: `encoding.type` is `hawkynt::encoding::type_` in Rust, `cipher.class` is
`hawkynt.cipher.class_` in Java and `Hawkynt.Cipher.Class_` in Visual Basic (but `Hawkynt.Cipher.Class` in C#, whose
keywords are lower-case), and the namespace `cipher.block.3way` is `Hawkynt.Cipher.Block.N3way`,
`hawkynt.cipher.block.n3way` and `HAWKYNT_CIPHER_BLOCK_N3WAY`.

Mapping is a pure function of the ID, the language and the root; no backend computes its own namespace from an ID.
`polypiler generate` takes the root as `--root-namespace <name>` (default `Hawkynt`, the empty string for none), an
option contributed by this area ([registered options](../cli/registered-options.md)).

## Naming rules of a catalogue

`polypiler-tooling catalog build` holds every index it builds to two rules and writes nothing when one is broken
(`PLY0908`, exit 1):

- **`namespace-collision`** — no two entries map to the same name, compared without case, in any language of the
  table. One diagnostic per colliding pair names the first language in the table's order in which the pair collides:
  `'color.dithering.bayer-8x8' and 'color.dithering.bayer8x8' both map to 'Hawkynt.Color.Dithering.Bayer8x8' for csharp`.
  A collision is never resolved by appending a number.
- **`id-shadows-namespace`** — an ID is not also the namespace of another entry: `checksum.crc32` and
  `checksum.crc32.table` cannot both exist, `'checksum.crc32' is both an algorithm and a namespace`.

Together they make the mapping injective per language over every catalogue that builds, and they keep the
`SingleAlgorithm` reading of a selector unambiguous.

## `catalog list`

```
polypiler-tooling catalog list [--catalog <path>] [--select <selector>] [--map <language>] [--root-namespace <name>]
```

Prints one line per entry the selector picks (every entry without `--select`), sorted by ID: the ID, and with `--map`
a space and its name in that language. The catalogue is found as `catalog check` finds it. A selector that is not one
is `PLY0901` with exit 2, one that picks nothing `PLY0901` with exit 1; an unknown language or a root that is not one
is `PLY0003`, exit 2.

```
$ polypiler-tooling catalog list --select file-formats.images --map csharp
file-formats.images.raster.qoi.reader Hawkynt.FileFormats.Images.Raster.Qoi.Reader
file-formats.images.raster.windows-bmp.reader Hawkynt.FileFormats.Images.Raster.WindowsBmp.Reader
file-formats.images.raster.windows-bmp.writer Hawkynt.FileFormats.Images.Raster.WindowsBmp.Writer
```

## Checked against the languages

`NamingIdentifierTests` (category `ExternalInterop`) compiles a one-line module of every name the mapper gives the
fixture's IDs, IDs whose segments are reserved words and a namespace with a leading digit: C# with Roslyn in process,
Rust with `rustc`, Perl with `perl -c`, Python with `ast.parse`, Java with `javac`, Go with `gofmt -e` (the package
clause), PHP with `php -l`, and the JavaScript names against the npm package-name rules with `node`.

## Limits

- `powerbasic` and `freebasic` list no reserved words yet. A name of two or more segments joined by `_` is never a
  keyword; only a one-segment namespace under an empty root can be one, and it is not suffixed.
- The identifier check covers the languages whose toolchain the lock names; Kotlin, Ruby, Visual Basic, Delphi, C,
  C++ and the BASIC dialects follow from the same casing rows and their reserved-word lists.
