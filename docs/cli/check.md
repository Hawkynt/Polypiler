# polypiler check

```text
polypiler check <path>... --from <language> [--to <language>] [--format text|json]
```

`check` says which functions of a source translate and what keeps the others from it, all in one run
([#4571](https://github.com/Hawkynt/Polypiler/issues/4571)). It imports the source and, with `--to`, runs the
passes and the check of the target language; it writes no file. The operands and the other options are those of
[`translate`](translate.md), a `.csproj`, `--exclude` and `--entry` among them, except for the options that say
what to write (`--output`, `--dump-ir`, `--type-report`, `--remarks`, `--explain-opt`, `--explain-types`).

## What is counted

| State | Meaning |
| --- | --- |
| translates | `translate` writes the function, with everything it needs. |
| refused | `translate` refuses the function or something it needs. |
| not checked | Another error keeps the function from being judged. |

- **C#** is judged function by function: a function has the state `translate --entry` gives it alone. A function
  is a method, a constructor, an operator, or a property, an indexer or an event whose accessors have code.
- A **generic** C# function is lowered for the types it is used with. It translates where a function that
  translates needs it, or `--instantiate` names it; where neither does, it is not checked, or refused when it is public.
- Source the C# compiler refuses (`PLY1000`, `PLY1003`) says nothing about the rest: the functions with such an
  error are refused, all others are not checked.
- **Every other language** is imported as a whole. Its functions are counted once the import succeeds; of a source
  the import refuses, the report has the reasons alone. What the target refuses of such a module belongs to its
  function where there is one, and leaves several not checked.

A reason is a code with its message, and blocks every function that needs the place it stands at. Those that block
most functions come first. A reason that blocks none stands in code no function needs, or is one that only the
functions together have.

## Output

```text
$ polypiler check p --from csharp --to powerbasic
3 functions: 1 translate, 2 refused, 0 not checked

PLY1002 (frontend) blocks 2 functions: 'a goto backwards or into another section' is not supported yet
  p/A.cs(4,59)
```

`frontend` is a refusal of the import, `backend` one of the target. The text names the first three places of a
reason; `--format json` has all of them, and every function with its state, as
[`check-report.schema.json`](../../spec/schemas/check-report.schema.json) describes. The diagnostics themselves go to
standard error, each once.

The exit code is the one `translate` gives for the same source and target: 0 where everything translates, else that of
the first diagnostic ([exit codes](exit-codes.md)). A wrong command line or a path that cannot be read gives no report.
