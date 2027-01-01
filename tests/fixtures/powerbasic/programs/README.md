# PowerBASIC programs

Golden programs of [PB-Compiler](https://github.com/Hawkynt/PB-Compiler) at
`8e2e306416a9cc53b55e049126cdb5bb4563e66e`, copied unchanged from its `tests` folder with the output
its runtime prints (`.expected`). PB-Compiler is licensed under the GNU Lesser General Public License
3.0; the copies keep that licence. The PowerBASIC frontend (#2348) imports each of them, and its tests
run them on the IR interpreter and, translated to C#, on .NET.

`MINI` and `WEIRD`, which include `TESTLIB.BI`, have no `.expected` in PB-Compiler; theirs is what
the program built by the pinned PB-Compiler for Linux (`pbc --platform x64`) prints.

`INPUTS` reads `INPUTS.IN` as its standard input.

`LINKDEMO` links the unit `MATHUNIT.PBU`, which is read from `MATHUNIT.BAS` beside it. `MATHUNIT` is
the unit itself, a program that prints nothing; PB-Compiler has no expected output for it.

`LOWLEVEL` uses inline assembler, which `pbc --platform x64` does not build. Its `.expected` is captured
from PowerBASIC 3.50 PBC.EXE under DOSBox-X (`PBC.EXE -CE T.BAS`), the program's `PRINT` sent to a file and
the source otherwise unmodified; it is the same as PB-Compiler's own `LOWLEVEL.expected`.

The program of PB-Compiler's `tests` folder that is not here is `INTREG`, which uses `REG`.
