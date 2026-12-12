# Evidence of ADR 0201 — memory dependencies on DIR

[ADR 0201](../../0201-dir-memory-dependencies.md) is decided on measurements of throw-away prototypes. Their
code is on the branch `2215-memory-dependencies-prototype` (`prototypes/MemDepSpike`), which is not merged. The
branch is `2205-dir-prototype` rebased onto `main`, plus one commit. In that commit, the lowering of `DirSpike`
reports the tree node of every opaque instruction, so the accesses of #2216 can be attached to DIR.

| File on the branch | What it is |
| --- | --- |
| `Accesses.cs` | the accesses of each DIR instruction, from `IrAccessQuery` (#2216): the node's own accesses, its operands' removed |
| `Cfg.cs` | dominators (Cooper, Harvey and Kennedy), dominance frontiers, liveness of a resource |
| `MemorySsa.cs` | options 1 and 3: the partitions of the ADR 0012 targets, construction, the clobber walker, removal |
| `Versions.cs` | options 3 and 2: a version threaded through DIR as an extra argument, merged by block parameters |
| `Forwarding.cs` | a store-to-load forwarding pass over MemorySSA, the same code for options 1 and 3 |
| `BruteForce.cs` | the oracle: the nearest clobbering instruction on every path back, without partitions or phis |
| `alias/AliasCases.cs` | eleven C# functions that stand in for the alias fixtures of #82, which do not exist yet |
| `Program.cs` | the harness: fixture choice, timing, allocation, precision, forwarding |

Run, from a checkout of the branch:

```bash
dotnet build prototypes/MemDepSpike -c Release
dotnet prototypes/MemDepSpike/bin/Release/net10.0/MemDepSpike.dll . <output folder>
```

[measurements.md](measurements.md) is the output of that run, as recorded for the decision. It holds:

- per fixture and option:
  - the converted functions, memory instructions, loads and stores;
  - the shape of the memory form;
  - the time of the shared access query and control-flow graph;
  - build time and allocation;
  - the time of all load clobber queries;
  - the cost of removing every store, one after the other;
- the totals;
- per fixture, the precision of `ClobberingAccess` against the oracle;
- the store-forwarding pass;
- the functions not converted, by reason;
- the lines of code of each file.
