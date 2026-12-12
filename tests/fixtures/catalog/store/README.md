# Catalogue store fixtures (#602)

`tree-a/` is a complete tree: `spec/catalog/` with two live documents and one deprecated, the language and type
documents they name, a pin table and the licence policy under `tooling/`, and `catalog/` with the vector set file,
`targets.json` and the expected `index.json`. That index was written by hand from the documents, never by the builder.

The other trees hold only what differs from `tree-a/`; a test copies `tree-a/` and lays them over it:

- `tree-stale/` - an `index.json` without the entry `demo.arithmetic.sum32`;
- `tree-orphan/` - an extra vector file that no document names;
- `tree-big/` - `sum32.yaml` whose first inline input is 1025 bytes, one over the limit.
