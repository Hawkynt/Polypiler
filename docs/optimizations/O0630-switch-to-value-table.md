# O0630 — Replace a switch that only chooses a constant by a table of the constants

<!-- status: implemented -->
> **Status: implemented.** The pass `SwitchToValueTable` in `Polypiler.Core.Optimize` runs in the pass pipeline of `translate` for the targets C#, JavaScript and Python ([#4609](https://github.com/Hawkynt/Polypiler/issues/4609)). Switched off with `--disable-opt O0630`.

## What it does

`switch (month) { case 1: return 31; case 2: return 28; … }` needs no jumps: the answer is an array. The
key less the smallest label, taken as unsigned, is the index, and one comparison tells whether it is in
the table. The constants are stored in the narrowest type that holds them.

It runs where the target keeps the jumps (`RuleTarget.ValueTables`). Adding up the days of random months
from 0 to 13 on an x86-64 desktop, per call:

| Target | `switch` | table |
|---|---:|---:|
| C# on .NET 10 | 24 ns | 10 ns |
| JavaScript in node 24.22.2 | 20 ns | 11 ns |
| Python, CPython 3.14.10 | 347 ns | 282 ns |
| Go | 10 ns | 10 ns |

Every other target keeps the switch. The compilers of C++ and Rust make the table themselves, Go gains
nothing, and the others were not measured.

## Example

`polypiler translate Snippet.cs --from csharp --to python` on

```csharp
public static int Days(int month) {
  switch (month) {
    case 1: return 31;
    case 2: return 28;
    case 3: return 31;
    case 4: return 30;
    default: return 0;
  }
}
```

### Before

With `--disable-opt O0630`:

```python
def days(month: int) -> int:
    match month:
        case 1:
            return 31
        case 2:
            return 28
        case 3:
            return 31
        case 4:
            return 30
        case _:
            return 0
```

### After

```python
_DAYS_VALUES = (31, 28, 31, 30)


def days(month: int) -> int:
    index: int = (month - 1) & 0xFFFFFFFF
    return _DAYS_VALUES[index] if index < 4 else 0
```

## When it applies

- Every section returns one constant, or gives a constant to the same variables. Each variable gets a
  table of its own; equal tables are made once.
- The constants are numbers, truth values or texts.
- The key is an integer of up to 32 bits.
- There are at least 4 labels, they are at least 40 % of the elements of the table, and the table has at
  most 1024 elements. A key between the labels gets the default.
- Without a default, the constant of a `return` right after the switch is one. Where there is none either,
  nothing happens outside the table, and every key between the labels must have a section.

The comparison goes where every value of the key has a label: by its type, or as `x & 3` or an unsigned
`x % 4`.

## How it is proven

By the form: the key is computed once, where the switch computed it, and nothing else of the switch has an
effect or can trap. `SwitchToValueTableTests` compares 5000 random switches (seed 630) over every key type
of up to 32 bits with and without the pass, for 32 arguments each.

## When it must not fire

- A section that calls something, computes a value or writes a variable the others do not.
- Labels far from each other, such as 1 and 1000000: the table would be larger than the program.
- A key between the labels where the switch does nothing: the table has no constant for it.
- A member of an enumeration as a key or a constant, which keeps its name in the switch.

## Switching it off

`--disable-opt O0630`; on at `--opt default`, off at `--opt none`.

## Interactions with other passes

It runs once, after the rules and before legalization, so that a table is one the source could have
declared. What it leaves is for [O0415](O0415-jump-table-dispatch.md), and
[O0351](O0351-lookup-table-elimination.md) may turn a table into a formula; neither is implemented yet.
