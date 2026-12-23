# O0603 — Remove block parameters nothing needs, with the instructions that only compute their arguments

<!-- status: implemented -->
> **Status: implemented.** `O0603DeadBlockParameterRemoval` is the first pass of the `DataFlow` stage, which
> runs at `--opt default` in the pipeline of `translate` between the rules and legalization
> ([#2212](https://github.com/Hawkynt/Polypiler/issues/2212), [IR.md](../architecture/IR.md),
> [PIPELINE.md](../architecture/PIPELINE.md)). Switched off with `--disable-opt O0603`.

## What it does

In DIR a local that a loop or a conditional carries is a parameter of the block where the paths join, and
every edge into that block passes its value (#2205). A loop that keeps updating a local nobody reads after
the loop carries a parameter that only feeds itself. O0603 finds what is needed and drops the rest:

- needed are the operands of every terminator, every instruction that may trap or has an effect, and the
  parameters of the entry block;
- a needed instruction needs its arguments, and a needed parameter needs the argument every edge passes
  it.

Every other parameter of a block other than the entry is removed together with its argument on every
edge, and then every instruction nothing needs; such an instruction is pure, so dropping it changes
nothing. The function is structured back into the tree afterwards.

## Example

```csharp
static int Count(int n) { int s = 0; int i = 0; while (i < n) { s = s + i; i = i + 1; } return i; }
```

### Before

```
fn Count(n: i32) -> i32 {
entry:
  jump loop(0, 0)
loop(s: i32, i: i32):
  c = lt i, n
  branch c, body(), exit()
body():
  t = add s, i
  u = add i, 1
  jump loop(t, u)
exit():
  return i
}
```

### After

```
fn Count(n: i32) -> i32 {
entry:
  jump loop(0)
loop(i: i32):
  c = lt i, n
  branch c, body(), exit()
body():
  u = add i, 1
  jump loop(u)
exit():
  return i
}
```

`--explain-opt` notes `O0603 dead block-parameter removal:` followed by the name of the function; the
remark the optimizer keeps for it details `parameter s of block loop`.

## When it applies

- The optimizer runs at `--opt default` and the function holds a block, that is a loop or a conditional
  (`IDirPass.Wants`); a function without one is never converted.
- The function holds no alternative (ADR 0400) and no block value; those stay trees.
- A parameter of a block other than the entry whose value reaches no terminator, no instruction that may
  trap or has an effect, and no needed parameter.

## When it must not fire

- A parameter of the entry block is a parameter of the function: it is never removed.
- A parameter whose value reaches a division, a remainder, a checked operation, a trapping conversion, a
  call, a load or a store stays, with everything that computes it: the trap or effect is observable
  even when the result is not.
- An instruction over a type other than a boolean or a fixed-size number is not taken as pure.

## Limits

The pass is linear in the values and blocks of the function. The stage charges every pass at least one
work unit per value and block, against the budget of the rule stage (64 units per statement and
expression node plus 10 000); a function that would go over it keeps its tree, reported as `PLY0352`
for the stage `dataflow`. With verification on, the changed DIR is checked by the DIR verifier and the
tree it structures back by the IR verifier; a failure is `PLY0353` and nothing is written.

## Determinism

Blocks and parameters are visited in arena order, the parameters of a block from the last to the first,
so the same input gives the same output and the same remarks.
