# polypiler search

```text
polypiler search <query> [--language <language>] [--limit <n>] [--format text|json] [--catalog <path>]
```

`search` turns a name somebody remembers into the catalogue ID that `generate` takes
([PRD §1.2](../prd/01-product-and-targets.md#s1-2), [§10](../prd/04-roadmap-and-delivery.md#s10)). It only reads
the catalogue ([#636](https://github.com/Hawkynt/Polypiler/issues/636)).

| Option | Meaning |
| --- | --- |
| `--language <language>` | Keep only algorithms whose source, or one of whose verified targets, is this language. It must be a language identifier `translate` knows, otherwise `PLY0003`. |
| `--limit <n>` | The most results, 1 to 1000; 20 by default. Anything else is `PLY0003`. |
| `--format text\|json` | The output format, `text` by default. |
| `--catalog <path>` | The catalogue directory or its `index.json`. Without it, the catalogue `POLYPILER_CATALOG` names, else the nearest `catalog/index.json` from the current directory upwards, else the one beside the executable ([model.md](../catalog/model.md)). |

## Matching and ranking

Every text is normalized the same way: lower-cased with the invariant culture, and every character that is not a
letter or a digit removed (`Floyd-Steinberg` gives `floydsteinberg`, `CRC-32` gives `crc32`). The query is split at
white space into terms, each normalized; empty terms are dropped, and a query left without a term is `PLY0003`.

An algorithm matches when **every** term occurs in at least one of its normalized ID, title, aliases or tags. Its score
is the sum, over the terms, of the best field the term occurs in:

| Field | Score |
| --- | --- |
| the ID equals the term | 100 |
| the ID contains it | 50 |
| the title contains it | 30 |
| an alias contains it | 20 |
| a tag contains it | 10 |

Results are sorted by score, highest first, then by ID (ordinal), and cut to `--limit`. Neither the machine's culture
nor the order of anything on disk changes them.

The targets shown are the languages the catalogue records at `verified` or higher, in the catalogue's order; a lower
state is not advertised. A language the catalogue writes as a spec reference (`LANGUAGES.csharp`) is shown as its
identifier (`csharp`).

## Output

```text
$ polypiler search Floyd-Steinberg --language rust
color.dithering.floyd-steinberg  Floyd-Steinberg dithering  [csharp → rust, perl]
1 result(s)
```

A target list without a verified language is `-`. Without a hit the single line is `no algorithm matches '<query>'`, and
the exit code is still 0. `--format json` writes
`{"query": "<query>", "results": [{"id", "title", "source", "targets", "score"}]}`.

## Diagnostics

| Code | Exit | When |
| --- | --- | --- |
| `PLY0003` | 2 | the query has no letter or digit, `--language` is unknown, `--limit` is outside 1 to 1000 |
| `PLY0018` | 1 | `catalogue index '<path>' not found`, or `catalogue index '<path>' is not valid: <problems>` when the index does not load |

The command reads an index that `polypiler-tooling catalog build` made and checked under the licence policy
([store.md](../catalog/store.md)); it computes nothing from the licence itself.
