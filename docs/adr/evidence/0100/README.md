# Evidence of ADR 0100 — the DIR representation

[ADR 0100](../../0100-dir-representation.md) decides on measurements of two throw-away prototypes.
Their code is on the branch `2205-dir-prototype` (`prototypes/DirSpike`), which is not merged.

| File on the branch | What it is |
| --- | --- |
| `Form.cs` | `IDirForm`, the interface both options implement |
| `Arena.cs` | option 1: block parameters in a mutable arena |
| `Records.cs` | option 3: block parameters in immutable records with an index side table |
| `Lowering.cs` | the shared SSA construction from the tree (Braun et al., CC 2013, block parameters for phis) |
| `Propagation.cs` | the shared constant propagation and commutative-operand canonicalisation |
| `Semantics.cs` | operation semantics, evaluated by `IrInterpreter` on tree nodes over constants |
| `Interpreter.cs` | a scalar DIR interpreter, to compare with `IrInterpreter` |
| `Program.cs` | the harness: fixture choice, timing, allocation, retained memory, agreement |

Run, from a checkout of the branch:

```bash
dotnet build prototypes/DirSpike -c Release
dotnet prototypes/DirSpike/bin/Release/net10.0/DirSpike.dll . <output folder>
```

[measurements.md](measurements.md) is the output of that run as recorded for the decision: per fixture
and option the converted functions, blocks, values, construction and rewrite times (median of 10),
allocation, retained memory and rewrite counts; the totals; the agreement with `IrInterpreter`; the
functions the prototype did not convert, by reason; and the lines of code of each file.
