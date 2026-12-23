# Catalogue model

Status: implemented ([#291](https://github.com/Hawkynt/Polypiler/issues/291)). `polypiler search` ([docs/cli/search.md](../cli/search.md)) reads this model;
`polypiler generate` is planned.

A catalogue directory holds `index.json` and the vector files it names. `CatalogLoader.Load`
(`Polypiler.Catalog`) turns it into a `Catalog` of immutable `CatalogEntry` records, one per algorithm, sorted
ordinally by ID. `index.json` is built from `spec/catalog/` by `polypiler-tooling catalog build` ([store.md](store.md), #602);
the document format of `spec/catalog/` is in [spec/README.md](../../spec/README.md).

## Identity

An `AlgorithmId` has 2 to 8 segments joined by `.`. Each segment starts with a lower-case letter and continues with
lower-case letters, digits and `-`. The whole ID is at most 128 characters. `Name` is the last segment and `Category`
is the rest. `checksum.adler32` is accepted; `adler32`, `Checksum.Adler32`, `checksum..adler32` and `checksum.32adler`
are not.

## The index

`index.json` is UTF-8 JSON with `schemaVersion` 1 and `entries`. Every property of an entry is present, and an empty
list stands for "none":

| Property | Meaning |
| --- | --- |
| `id`, `title`, `summary` | the identity and what the algorithm is |
| `aliases` | further lookup keys, checked by `alias-collision` |
| `tags` | search facets |
| `source` | `repository`, `commit`, `path`, `language` and `profile` (or `null`) of the implementation that is translated |
| `alternates` | further implementations of the same identity, in the shape of `source`; they serve as oracles and are never translated or packaged |
| `exports` | `name` and `signature` of each callable |
| `variants` | `name` and string `parameters` |
| `vectors` | `export`, `input` and `output` as hex, `origin` (`upstream`, `published`, `independent`) and `reference` |
| `vectorSets` | `export`, `file` (a `*.vectors.json` file relative to the catalogue directory, whose `fixture` is `catalog.<id>`), `origin` and `reference` |
| `determinism` | `deterministic`, `seeded` or `nondeterministic` |
| `exactness` | `exact` or `tolerance` |
| `licence` | the SPDX expression of the source |
| `redistribution` | `allowed`, `notice-required` or `blocked` |
| `obligations` | `kind` (`notice`, `attribution`, `source-offer`, `no-redistribution`, `research-only`), `text` and `appliesTo`; they travel with every derived artefact |
| `targets` | `language`, `profile` and the gate `state` (`planned` … `performance-validated`) |

Vector bytes are kept exactly as written. The vectors of a vector set are read when `Catalog.Vectors(entry)` asks
for them. The loader checks only that each file exists, can be read and belongs to the entry.

## What the licence decides

The entry does not store two values; the loader computes them from the licence policy
(`tooling/licensing/policy.yaml`, [#40](https://github.com/Hawkynt/Polypiler/issues/40)):

- **`SourceUse`.** It is `Translate` when the expression is allowed in a distribution. It is `ReferenceOnly` when
  the expression is not allowed there but is reference-only: the source may then be read and run out of process as
  an oracle, and is never translated or copied. In every other case, including an expression that does not parse,
  it is `None`. `OR` takes the better operand and `AND` the worse.
- **`OutputLicence`.** It is the licence everything derived from the entry carries: `GPL-3.0-or-later` when the
  expression cannot be satisfied without an identifier of the GPL family, otherwise the expression unchanged.
  So `GPL-3.0-only` and `MIT AND GPL-3.0-only` give `GPL-3.0-or-later`, while `MIT OR GPL-3.0-only` and
  `LGPL-3.0-or-later` stay as written.

The policy lives in `Polypiler.Tooling`, a layer above the catalogue, so the loader asks it through the port
`ILicenceRules`. `PolicyLicenceRules` implements that port over `LicencePolicy`.

## Rules

Any problem keeps the whole catalogue from loading (`Catalog` is `null`); an entry is never accepted with a problem
attached.

| Rule | Broken when |
| --- | --- |
| `index-format` | the index is missing, not JSON, of another `schemaVersion`, or has an unknown or missing property or a value of the wrong kind |
| `id-grammar` | an ID breaks the grammar above |
| `unique-id` | an ID occurs twice |
| `alias-collision` | an alias equals another entry's alias or the last segment of another entry's ID, both lower-cased with the invariant culture and stripped of everything but letters and digits |
| `use-requires-blocked` | `SourceUse` is not `Translate` and `redistribution` is not `blocked` |
| `gpl-needs-notice` | `OutputLicence` is `GPL-3.0-or-later` and `redistribution` is `allowed` |
| `obligation-missing` | `redistribution` is `notice-required` without an obligation of kind `notice` or `attribution` |
| `vector-set-missing` | a vector set's file is absent, unreadable, or of another fixture |
| `export-unknown` | a vector or vector set names an export the entry does not declare |
| `alternate-is-source` | an alternate equals `source` |

## Sources

`Catalog.ResolveSource(entry)` finds the local file of an entry's source and never fetches anything. The tree root
is the nearest ancestor of the catalogue directory that holds `tooling/corpus/corpus.yaml`; when none does, it is the
parent of the catalogue directory. When that pin table lists the source's repository, the file is
`corpus/upstream/<owner>/<repo>@<commit>/<path>` under the tree root, imported by `polypiler-tooling corpus import`.
Otherwise the file belongs to the tree itself and is `<path>` under the root. A file that does not exist resolves to
`null`.

## Finding and checking a catalogue

`CatalogLocator.Default()` returns the first of these that applies:

1. the environment variable `POLYPILER_CATALOG`;
2. the nearest `catalog/index.json` in the current directory or one of its ancestors;
3. `catalog/index.json` in the application's base directory.

If none applies, it returns `null`.

`polypiler-tooling catalog check [--catalog <path>]` loads a catalogue and prints each problem as `PLY0900`
("catalogue entry '<id>' violates rule '<rule>': …"). It exits with 1 when there is a problem. The fixtures of
`tests/fixtures/catalog/model/` are a good catalogue and one broken copy per rule.
