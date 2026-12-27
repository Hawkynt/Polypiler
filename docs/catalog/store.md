# Catalogue store

Status: implemented ([#602](https://github.com/Hawkynt/Polypiler/issues/602)).

`catalog/index.json` is a derived file. The reviewed documents of `spec/catalog/` are the truth (PRD §4.1), and
`polypiler-tooling catalog build` makes the index from them; nobody edits it by hand. The format of the index is that
of the [catalogue model](model.md).

```
polypiler-tooling catalog build [--spec <dir>] [--catalog <dir>] [--check]
```

The defaults are `spec/catalog` and `catalog`. `--spec` names the `catalog` folder of a spec root; the rest of that
root (the language and type documents) resolves the references of the documents. Without `--check` the command
writes `<catalog>/index.json` through a temporary file in the same folder, so a failed build leaves an existing index
untouched. With `--check` it writes nothing and compares the bytes it would write with the file on disk. Standard
output is `<catalog>/index.json: <n> entries (<m> deprecated omitted)`, and `up to date` after a check that passes.

## From document to entry

- One entry per document whose `status` is `draft` or `normative`; `deprecated` documents are left out and counted.
- `id` is `spec.algorithm` and `title` is the document's `title`. Every other property of the entry is copied from
  `spec:`; an absent optional list becomes `[]`, an absent `source.profile` becomes `null`. A variant parameter that
  is not a string is written as its JSON text (`width: 32` becomes `"32"`). `requires` and `artifacts`, and the
  `licence` of an alternate, belong to the document only and are not part of the index.
- `targets` are the rows of `<catalog>/targets.json` ([#603](https://github.com/Hawkynt/Polypiler/issues/603)) for
  the ID, as `language`, `profile` and `state`, sorted by language and then profile. When several variants have a row
  for the same target, the lowest state is kept, so no variant's state is raised. Without the file, or without rows
  for the ID, `targets` is `[]`.

## Canonical form

Entries are sorted ordinally by ID and every property is written in the order of the model's table, with two-space
indent, LF line ends and one trailing newline, as UTF-8 without a byte order mark. Vector bytes are written as
upper-case hex. No time, host or path enters the file, so the same documents and targets file always give the same
bytes; the order of the files on disk and their line ends make no difference. `IndexWriter.Serialize`
(`Polypiler.Catalog`) writes this form from loaded entries.

## Store rules

Each is reported as `PLY0902` (`catalogue index '<path>' is stale or inconsistent: <reason>`, exit 1), and nothing is
written:

| Reason | When |
| --- | --- |
| `spec tree is invalid` | `spec validate --family catalog` finds an error; its findings are printed first |
| `entry '<id>': vector of <n> bytes must be a vector set` | an inline `input` or `output` is longer than 1024 bytes |
| `vector file '<path>' is referenced by no entry` | a file under `<catalog>/vectors/` that no live entry's `vectorSets[].file` names |
| `vector file '<path>' does not exist` | a `vectorSets[].file` that is not there |
| `targets file 'targets.json' …` | the targets file is not JSON, has no `targets` list, or has a row without ID, language, profile or a gate state |

The built index is then loaded through `CatalogLoader` with the licence policy; a model rule it breaks is reported as
`PLY0900` and nothing is written. Last it is held to the [naming rules](naming.md#naming-rules-of-a-catalogue): two
entries with one target name, or an ID that is also a namespace, are `PLY0908`, and nothing is written. With `--check`, the reasons for an index on disk that is not the rebuild are, per
entry in ID order, `entry '<id>' is missing from the index`, `entry '<id>' has no document` and
`entry '<id>' differs from its document`; when the entries agree but the bytes do not, `index is not in canonical
form`; without a file, `index does not exist`. A `--spec` folder that does not exist is `PLY0004`, an index that cannot
be written `PLY0005`.

The generated-documents job of `ci.yml` runs `catalog build --check` on the repository, so a pull request that
changes a document without rebuilding the index fails.

## Where the code is

`IndexWriter` lives in `Polypiler.Catalog/Store/`. `CatalogIndexBuilder` and the verb live in `Polypiler.Tooling`
(`Catalog/Store/CatalogIndexBuilder.cs`, `Catalog/BuildVerb.cs`), because the builder reads a `SpecTree` and runs the
spec validator, which are tooling and one layer above the catalogue in `tooling/ci/module-rules.yaml`. The fixtures
are in `tests/fixtures/catalog/store/`.
