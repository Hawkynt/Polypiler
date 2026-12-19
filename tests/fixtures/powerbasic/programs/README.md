# PowerBASIC programs

Golden programs of [PB-Compiler](https://github.com/Hawkynt/PB-Compiler) at
`0d73acbea185a2597357d53f7ce9acb44758ba76`, copied unchanged from its `tests` folder with the output
its runtime prints (`.expected`). PB-Compiler is licensed under the GNU Lesser General Public License
3.0; the copies keep that licence. The PowerBASIC frontend (#2348) imports each of them, and its tests
run them on the IR interpreter and, translated to C#, on .NET.

The programs of PB-Compiler's `tests` folder that are not here use what the frontend does not import
yet: `OPEN` (`FILEIO1`, `RANDFILE`, and `MINI` and `WEIRD` through `TESTLIB.BI`), `INPUT` (`INPUTS`),
`REG` (`INTREG`), a `$LINK` unit (`LINKDEMO`), inline assembler (`LOWLEVEL`), `ON ERROR` (`ONERR`,
`ONERRNXT`) and `PRINT USING` (`PRTUSING`); `MATHUNIT` has no expected output.
