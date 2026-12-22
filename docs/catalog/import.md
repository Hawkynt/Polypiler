# Catalogue import

Status: implemented ([#600](https://github.com/Hawkynt/Polypiler/issues/600)).

The upstream repositories hold several hundred algorithms. None of them is entered into `spec/catalog/` by hand: a
reviewed *family descriptor* says which files become which catalogue IDs and what may be taken from them, and
`polypiler-tooling catalog import` finds each file at its pin, checks its licence, obtains the vectors by running code
out of process or from a named publication, and writes the documents. What a descriptor may ask for is bounded by
each file's licence, so a reference-only file gives identity and vectors and nothing else, and a GPL file brings its
label into everything generated from the entry.

```
polypiler-tooling catalog import --family <file> [--check]
```

The command works in the tree of the current directory. It reads `tooling/corpus/corpus.yaml` and the files imported
under `corpus/upstream/` by `polypiler-tooling corpus import`, the licence policy `tooling/licensing/policy.yaml`, the
protocol registry `tooling/catalog/protocols.yaml` and the toolchain lock. It writes, per entry,
`spec/catalog/<id path>.yaml`, the vectors too large to be inline as `catalog/vectors/<id>.vectors.json`, and once per
run the import log `artifacts/catalog/import/<family>.log.json`. Standard output names every file written and ends
with `family '<family>': <n> of <m> entries imported`. With `--check` nothing is written; a file that would change is
`PLY0091` (`generated document out of date: '<path>' differs` or `is missing`) and the command exits 1.

The tool never seals a vector file into the golden lock (the importing issue runs `polypiler-tooling integrity seal`)
and never rebuilds the index (run `polypiler-tooling catalog build` after an import, [store](store.md)).

## The descriptor

`tooling/catalog/families/<family>.yaml`, checked against `spec/schemas/catalog-family.schema.json`; a descriptor that
breaks it is `PLY0040` with the JSON pointer of the offending value. The demonstration is
[`tooling/catalog/families/demo.yaml`](../../tooling/catalog/families/demo.yaml).

```yaml
schema: 1
family: cipher-checksum          # [a-z][a-z0-9-]*
repository: Hawkynt/Hawkynt.github.io
issue: CAT-IMP-CIPHER-CHECKSUM   # the backlog ID that owns the family
take: [identity, vectors]        # a subset of identity, vectors, source; identity is mandatory
entries:
  - id: checksum.adler32
    title: Adler-32
    aliases: [adler]
    tags: [checksum, zlib]
    summary: Adler-32 checksum as used by zlib
    path: Cipher/algorithms/checksum/adler.js
    language: javascript
    profile: node-es2022
    exports: [{name: adler32, signature: "(bytes: u8[]) -> u32"}]
    variants: []
    requires: [TYPES.u32]
    determinism: deterministic
    exactness: bit-exact          # written as 'exact'
    obligations: []
    merge: none                   # none | alternate | source
    status: draft                 # draft | normative
    vectors:
      - {extractor: cipher-node, export: adler32, algorithm: "Adler-32"}
      - {extractor: published, export: adler32, reference: "RFC 1950 §8.2; zlib adler32",
         values: [{input: "616263", output: "024D0127"}]}
```

`repository` is a repository of the corpus manifest, whose files are read at its pin, or `Hawkynt/Polypiler`, this
tree, whose files are read from the working tree at the commit `git rev-parse HEAD` names (forty zeros outside a git
checkout). A file that is not there is `PLY0025`. The output of the demonstration family is not committed: this tree is
no repository of the corpus manifest, so the `pin-matches-corpus` rule of `spec validate` refuses a document whose
source it is; the family exists to exercise the tool end to end.

## What `take` allows

The licence of the file is what the detector of [#40](https://github.com/Hawkynt/Polypiler/issues/40) determines: an
`SPDX-License-Identifier` header, an override of the policy, or the nearest licence file, with the repository's
declared licence choosing among texts that several identifiers share.

| Status of the file | `identity` | `vectors` | `source` | Written `licence` / `redistribution` |
| --- | --- | --- | --- | --- |
| allowed, not GPL | yes | yes | yes | detected expression / `notice-required`, with a `notice` artefact |
| allowed, GPL family (`GPL-2.0-or-later`, `GPL-3.0-only`, `GPL-3.0-or-later`) | yes | yes | yes | as above, plus the obligation `{kind: output-licence, text: GPL-3.0-or-later, appliesTo: all}` |
| reference-only (`GPL-2.0-only`, AGPL) | yes | yes | **no** → `PLY0904` | detected expression / `blocked`, no artefacts |
| denied or undetermined | **no** → `PLY0904` | no | no | nothing is written |

`identity` is the ID, title, aliases, tags, summary, exports and variants, all written by the descriptor's author; the
tool copies no text out of the upstream file. With `source` the document lists `{kind: source, path}` among its
artefacts; without it the entry can be found and tested against but not generated. The `notice` artefact is the file
itself when its own header declares the licence, else its nearest licence file.

The GPL label is the obligation the `copyleft-obligation` rule of the spec validator requires (#1116), which is how
`OutputLicence` is derived for everything generated from the entry. The issue text wrote it as a `notice` with an
empty `appliesTo`; the schema of #50 needs a non-empty `appliesTo` and the validator the kind `output-licence`, so the
label is written in the form both accept.

## Extractors

Every vector records its origin and where it was taken from. Processes run through the cross-language runner of
[#44](https://github.com/Hawkynt/Polypiler/issues/44) as untrusted code: in the sandbox, without a network, within 60 s
of wall time, with the tree visible read-only so the corpus file is read in place and never copied. A host whose
sandbox cannot isolate refuses the run (`PLY0903 … could not run`).

| Extractor | Fields | Origin | Reference |
| --- | --- | --- | --- |
| `cipher-node` | `algorithm` | `upstream` | `<path>#<algorithm>[<index>]` |
| `reference-run` | `toolchain`, `command`, `inputs`, `implementation` | `upstream` or `independent` as declared | `reference-run: <toolchain> <command>` |
| `published` | `reference`, `values` | `published` | the `reference` |

- `cipher-node` runs `node tooling/catalog/extractors/cipher-node.mjs <file> <algorithm>`. The script requires the
  `AlgorithmFramework.js` (and `OpCodes.js`) found above the file, lets the file register its algorithms and prints one
  JSON line `{"index","input","expected"}` in hex per embedded test case of the algorithm of that name that the file
  itself registers. The descriptive strings of the test cases are not read.
- `reference-run` runs `command` once per input, `{input}` replaced by the input in hex and `{root}` by the tree root,
  and reads the expected bytes as one hex line from standard output.
- `published` takes the values typed into the descriptor from the named document.

A block may name a `protocol`; `direct` (one call, arguments in, result out) is always registered, any other must be
listed in `tooling/catalog/protocols.yaml` by the import issue that introduces it, with its binding rows. The tool
checks only that the name is registered and passes the vector through unchanged.

Failures are `PLY0903 import of '<id>' failed: <reason>`: `extractor '<name>' exited with <code>[: <last stderr line>]`,
`extractor '<name>' could not run: <cause>`, `extractor '<name>' returned no vector`,
`algorithm '<name>' is not registered by <path>`, `output is not hex`, `timed out after 60 s` and
`vector is malformed: <detail>` (an unregistered protocol, a line of the wrong shape, an empty output).

## Agreement and status

When two blocks of one entry give a value for the same export and input, the values must be equal. A difference is
`PLY0905 '<id>': vector for input <hex> is <hex> here and <hex> in family '<family>'` and the entry is not written,
unless the upstream-side block says `onMismatch: demote`: then the upstream value is dropped, the entry is written as a
`draft` and the import log records `differs` with both values. Equal values record `reproduced`; an entry whose
blocks share no input records `not-compared`.

```json
[{"id": "demo.checksum.fletcher16", "status": "draft", "vectors": {"upstream": 0, "published": 1, "independent": 3},
  "agreement": "reproduced", "detail": "1 input reproduced"}]
```

`status: normative` needs at least one vector of origin `published` or `independent` (`PLY0909`, PRD §11.2); a draft
may carry upstream vectors only and can then never be recorded as `verified`.

## Output

Each document carries the metadata block of the spec validator (`version: 1`, the status, `issue` of the descriptor,
`introducedIn: P4`, `owner` the repository's owner) and the body of the [catalogue schema](model.md);
`source.commit` is the pin. Its first line names the family and the descriptor that wrote it:

```yaml
# Imported by polypiler-tooling catalog import from family 'demo' (tooling/catalog/families/demo.yaml); edit the descriptor, not this file.
```

Vectors of at most 1024 bytes per side are written inline (an empty input as `input: ""`); larger ones go to
`catalog/vectors/<id>.vectors.json` (the next block's to `<id>.<n>.vectors.json`) in the vector-file format of
[#39](https://github.com/Hawkynt/Polypiler/issues/39) and are listed under `vectorSets`. Every string is quoted, the
lines end in LF, entries and vectors keep descriptor order, so a second run changes no byte.

## Merge

An ID whose document another family wrote (or that was written by hand, family `hand-written`) is
`PLY0905 '<id>' is already defined by family '<family>' (<descriptor>)` unless the entry says:

- `merge: alternate` — this file joins `alternates` with its licence (replacing an earlier record of the same file)
  and its vectors are appended; the source, the identity and the owning family stay;
- `merge: source` — this file becomes `source` and the previous source moves to `alternates`; allowed only for a file
  whose licence is allowed (`PLY0904 … taking 'merge: source'`).

A vector that contradicts an existing one for the same export and input is never merged:
`PLY0905 '<id>': vector for input <hex> is <hex> here and <hex> in family '<family>'`. Re-importing the owning family
rewrites the document from its descriptor.

One failing entry does not stop the others; nothing is written for a failing entry. The exit code is 8 when a licence
refused an entry, 1 for any other error, 0 otherwise.

## Where the code is

- `Polypiler.Catalog/Import/` — `FamilyDescriptor` and `FamilyDescriptorLoader`, `IVectorExtractor` with
  `CipherNodeExtractor`, `ReferenceRunExtractor` and `PublishedExtractor`, `SandboxedExtractorRunner`,
  `ProtocolRegistry`, `CatalogDocument` and `FamilyImporter`.
- `Polypiler.Tooling/Catalog/ImportVerb.cs` and `CorpusSourceFiles.cs` — the verb, and the corpus and licence detector
  behind `ISourceFiles`.
- `tooling/catalog/extractors/cipher-node.mjs`, `tooling/catalog/protocols.yaml`, `tooling/catalog/families/`.
- Tests: `Polypiler.Tests/Catalog/Import/`, `tests/features/catalog/cat-import-tool.feature`,
  `tests/fixtures/catalog/import/`.
