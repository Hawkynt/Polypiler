# The VBScript backend

**Status:** implemented for the VBScript 5.8 subset of the README support matrix
([#1133](https://github.com/Hawkynt/Polypiler/issues/1133)), with arrays shared by two holders
copied only where no run can tell ([#1772](https://github.com/Hawkynt/Polypiler/issues/1772)),
checked by Microsoft's cscript and by Wine's. Related: [VBScript frontend](VBSCRIPT-FRONTEND.md).

The backend (`Polypiler.Core.Backends.VBScript`) writes a verified IR module as a standalone VBScript
5.8 script for Windows Script Host. The README support matrix lists what it emits. This page covers
the parts where VBScript's semantics differ from the IR's.

```mermaid
flowchart LR
  IR[IR module] --> L[Legalize: float and integer library helpers]
  L --> A[Array copies: the ones no run can tell from sharing]
  A --> W[Writer: .vbs text]
  W --> C[Check: refusals PLY2650-2652]
  W --> O[cscript oracle]
```

## An array two holders share

In the IR an array is a reference: two variables given one array hold the same array, and a change
through one is seen through the other. VBScript copies an array when it assigns it, returns it from a
function or stores it in a field. A plain `b = a` would therefore lose the sharing silently. Take
`var b = a; b[0] = 7; return a[0];`: the IR computes 7 and the script returned 0 (#1772).

The backend shares no array through an object. It writes a copy only where no run can tell it from
sharing, and refuses every other copy with `PLY2650`. The message names the array and the place it was
assigned to, for example `the array a assigned to b, which VBScript would copy where the IR shares it`
(`Writing/VBScriptEmitter.ArrayCopies.cs`).

The copies it checks are a declaration or assignment of a local, a store into a field, a global
initialized with another global's array, and a return. The value checked is a local, a global or a
field that holds an array, or a conditional between such values. The IR has no arrays of arrays, a
constant table is never a value, and a global array is never assigned. That leaves no other form.

An array that an expression makes (`ply_new_arr`, `Array(...)`, a call's result) has one owner, so it
is assigned as it is. The same holds for a copy whose source is a local of the function that is no
parameter and that no lambda captures, if the copy is either:

- **a move.** The block wrote the source earlier and reads it only between that write and the copy.
  After the copy, nothing reaches the array through the source. In a loop, each pass copies an array
  that the same pass has just made.
- **a reading copy into a local that no lambda captures.** Only the later statements of the same block
  read the target, and they only index it or take its length. They also only index or measure the
  source until the block gives the source another array. So neither the target nor the source changes
  the array while the copy is read.

A return hands over a local of the function that no lambda captures, because nothing reaches that
local after the return. A return of a parameter, a field, a global or a captured local is refused:
the caller would get a copy that the other holder does not see.

These rules are deliberately narrow and refuse some copies that no run could observe. They let
through the temporaries that the frontends and the legalization make, such as the array a `ReDim
Preserve` builds or the one a `For Each` walks. The VBScript fixtures translate as before. An array
parameter is still `ByRef`, which shares the caller's variable.

A copy made by a collection element (`ply_List`, `ply_Map`) or by a field passed as a `ByRef`
argument (`F(o.items)`) is not covered here.
