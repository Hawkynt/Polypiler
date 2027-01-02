# polypiler translate: files and folders

```text
polypiler translate <path>... --from <language> --to <language> --output <directory> [--exclude <glob>]... [--implicit-usings] [--entry <type[.member]>]...
polypiler translate <project>.csproj --from csharp --to <language> --output <directory> [--entry <type[.member]>]...
```

This page says what the operands mean; `polypiler help translate` lists every option. What of a source
translates, and what keeps the rest from it, says [`polypiler check`](check.md) before anything is written.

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
| `--entry <type[.member]>` | C#: a type with its public members, or the members of a name; repeatable. Only what the entries need is translated, see [Entries](#entries). |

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

## C# projects

A `.csproj` stands for the files it has compiled and for those of every project it references, each read
once. It is the only operand, and `--exclude` and `--implicit-usings` are refused beside it. The project is
read as data: neither MSBuild nor a target, task or source generator runs, and no package is restored.

- **Read:** `Microsoft.NET.Sdk` projects with their default globs, `Compile` (`Include`, `Exclude`, `Remove`),
  `EnableDefaultItems`, `EnableDefaultCompileItems`, `DefaultItemExcludes`, `ImplicitUsings`, `Using`,
  `DefineConstants` and the symbols of the framework, `LangVersion`, `AllowUnsafeBlocks`,
  `CheckForOverflowUnderflow`, `ProjectReference`, `Import`, and the nearest `Directory.Build.props` and
  `Directory.Build.targets` above the project. The configuration is `Release`.
- **Frameworks:** of several `TargetFrameworks` the one nearest to .NET 10 is taken; one with a platform,
  `net10.0-windows`, is not known.
- **Conditions** have `==`, `!=`, `and`, `or`, parentheses and properties. Any other, such as `Exists(…)`,
  refuses the project with `PLY1005` where its value decides, and so does a property function in a value the
  import needs, `Choose`, another SDK and a name of the machine such as `$(OS)`.
- **Missing:** a project, source or import that is not there, and a project without a C# file, are `PLY1006`.
- **Packages:** a type no file declares is refused with its package and the place of its use, `PLY1007`.
- All files are one compilation: referenced projects need the same `LangVersion` and overflow check, and a
  `global using` of one project holds for all of them.

## Entries

With `--entry` everything the entries do not need is neither translated nor reported, so one class the import
does not take does not spoil a project. An entry is a name or the end of one, `Lz4Compressor`,
`Dictionary.Lz4.Lz4Compressor.Compress`; one that fits several types is refused with their names. The
overloads of a method are one entry. The first entry names the module.

Needed is what a needed declaration names. A needed type also brings its instance fields, its static
constructor, operators of conversion, members the language calls by itself (`GetEnumerator`, `Dispose`), the
members that override or implement a needed or an external one, and all its constructors where none is
named. A static field nothing names stays where its initializer changes other static state.

## The manifest

`polypiler.manifest.json` lists every input with its SHA-256, and [`verify`](verify.md) checks those that
are still there; of a project these are the project files and the sources the translation needed. The recorded command names the files one by one, or the project, so that it writes the same output when
the folder has got others since. The licence of the output joins those the inputs state in their
`SPDX-License-Identifier` headers by `AND`; when one of them states none, it is `NOASSERTION`.
