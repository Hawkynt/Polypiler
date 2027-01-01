# polypiler translate: files and folders

```text
polypiler translate <path>... --from <language> --to <language> --output <directory> [--exclude <glob>]... [--implicit-usings]
```

This page says what the operands mean; `polypiler help translate` lists every option.

- A **file** is read whatever its extension.
- A **folder** stands for its files with the extensions of `--from`, at any depth. Left out are `bin`,
  `obj`, `node_modules`, every name that starts with a dot, and the output directory when it lies in the
  folder. A folder without such a file is `PLY0004`, with the extensions looked for.
- A **symbolic link** in a folder is not followed to another folder, and to a file only within the folder.
- All operands together are one program of one language. A file named twice is read once, and neither the
  order of the operands nor their spelling changes the output.
- C# and Kotlin take several files. The frontend of every other language takes one; a second is refused by
  name with `PLY0003`, before anything is written.

| Option | Meaning |
| --- | --- |
| `--exclude <glob>` | Leaves files and folders out of the folders named, not a file named itself; repeatable. `*` stands for any characters of a name, `?` for one, `**` for any number of folders. A glob without `/` is held against each name at any depth (`Tests`, `*.g.cs`), one with `/` against the path from the folder (`src/*.cs`, `/Program.cs`). |
| `--implicit-usings` | C#: every file has the usings the .NET SDK adds to a project with `ImplicitUsings`. |

| `--from` | Extensions |
| --- | --- |
| `csharp` | `.cs` |
| `javascript` | `.js`, `.mjs`, `.cjs` |
| `python` | `.py` |
| `rust` | `.rs` |
| `perl` | `.pl`, `.pm` |
| `batch` | `.bat`, `.cmd` |
| `msil` | `.dll`, `.exe` |
| `jvm` | `.class`, `.jar` |
| `elf` | `.elf`, `.so`, `.o` |
| `cpp` | `.cpp`, `.cc`, `.cxx` |
| `vbscript` | `.vbs` |
| `visualbasic` | `.vb`, `.bas`, `.cls` |
| `go` | `.go` |
| `powerbasic` | `.bas` |
| `kotlin` | `.kt` |
| `java` | `.java` |
| `x86-asm` | `.asm` |
| `c` | `.c` |

## The manifest

`polypiler.manifest.json` lists every input with its SHA-256, and [`verify`](verify.md) checks those that
are still there. The recorded command names the files one by one, so that it writes the same output when
the folder has got others since. The licence of the output joins those the inputs state in their
`SPDX-License-Identifier` headers by `AND`; when one of them states none, it is `NOASSERTION`.
