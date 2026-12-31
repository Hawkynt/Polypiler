using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The files of a PowerBASIC program (#2352) on the IR interpreter's in-memory directory: what the program
/// prints, the exit status of an error it does not handle and the files it leaves. The outputs of the
/// programs without a host of their own are those of PB-Compiler's portable runtime, captured from
/// <c>pbc --platform x64</c> at Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e.
/// </summary>
[TestFixture]
public sealed class PowerBasicFileTests {

  /// <summary>Runs a program; the status is <see langword="null"/> where it ends without <c>Exit</c>.</summary>
  private static (string Output, int? Status, FixedHost Host) Run(string source, Action<FixedHost>? setup = null) {
    var module = PowerBasicRun.Module("T.BAS", source);
    var host = new FixedHost([], new Dictionary<string, string>());
    setup?.Invoke(host);
    int? status = null;
    try {
      IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    } catch (IrExitException exit) {
      status = exit.Status;
    }

    return (host.Output, status, host);
  }

  private static void Add(FixedHost host, string path, string text) {
    var file = host.Open(path, IrHostMode.Write);
    file.Write(Encoding.Latin1.GetBytes(text));
    file.Close();
  }

  private static string Content(FixedHost host, string path) => Encoding.Latin1.GetString(host.Files[path]);

  private static readonly object?[][] _errors = [
    ["OPEN \"NONE\" FOR INPUT AS #1", "Error 53 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #16", "Error 52 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #0", "Error 52 \n", 3],
    ["PRINT #0, 1", "Error 52 \n", 3],
    ["PRINT #3, 1", "Error 52 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: OPEN \"B\" FOR OUTPUT AS #1", "Error 55 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: CLOSE: OPEN \"A\" FOR INPUT AS #1: LINE INPUT #1, a$", "Error 62 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: CLOSE: OPEN \"A\" FOR INPUT AS #1: PRINT #1, 1: PRINT LOF(1)", " 0 \nafter\n", null],
    ["OPEN \"A\" FOR OUTPUT AS #1: INPUT #1, a", "Error 62 \n", 3],
    ["OPEN \"A\" FOR APPEND AS #1: LINE INPUT #1, a$", "Error 62 \n", 3],
    ["OPEN \"A\" FOR BINARY AS #1: GET #1, -1, a%: PRINT a%; LOC(1)", "Error 63 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: CLOSE: NAME \"A\" AS \"A\": PRINT LOF(0)", "Error 52 \n", 3],
    ["KILL \"NONE\"", "Error 53 \n", 3],
    ["KILL \"D\\NONE\"", "Error 76 \n", 3],
    ["OPEN \"NODIR\\A\" FOR OUTPUT AS #1", "Error 76 \n", 3],
    ["FOR i = 1 TO 16: OPEN \"F\" + STR$(i) FOR OUTPUT AS FREEFILE: NEXT", "Error 67 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"x\": PRINT LOF(1): OPEN \"NONE\" FOR INPUT AS #2", " 3 \nError 53 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT EOF(1)", "Error 54 \n", 3],
    ["NAME \"NONE\" AS \"B\"", "Error 53 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: PUT$ #1, \"x\": GET$ #1, 1, a$: PRINT \"[\"; a$; \"]\"", "[]\nafter\n", null],
    ["OPEN \"A\" FOR OUTPUT AS #1: SEEK #1, 5: PUT$ #1, \"x\": PRINT SEEK(1)", " 6 \nafter\n", null]
  ];

  [TestCaseSource(nameof(_errors))]
  public void Error_EndsTheProgramWithItsNumber(string program, string expected, int? status) {
    var (output, exit, _) = Run(program + "\nPRINT \"after\"\n");
    Assert.That((output, exit), Is.EqualTo((expected, status)));
  }

  [Test]
  public void Error_ClosesTheFilesFirst() {
    var (output, status, host) = Run("OPEN \"OUT\" FOR OUTPUT AS #1\nPRINT #1, \"kept\"\nOPEN \"NONE\" FOR INPUT AS #2\n");
    Assert.That((output, status, Content(host, "OUT")), Is.EqualTo(("Error 53 \n", 3, "kept\r\n")));
  }

  private static readonly object[][] _hostErrors = [
    // A file the host refuses, a directory where a file is wanted, a file where a directory is.
    ["OPEN \"LOCKED\" FOR INPUT AS #1", (Action<FixedHost>)(host => { Add(host, "LOCKED", "x"); host.Deny("LOCKED"); }), "Error 75 \n"],
    ["OPEN \"DIR\" FOR INPUT AS #1", (Action<FixedHost>)(host => host.AddDirectory("DIR")), "Error 75 \n"],
    ["OPEN \"FILE\\X\" FOR OUTPUT AS #1", (Action<FixedHost>)(host => Add(host, "FILE", "x")), "Error 76 \n"],
    ["OPEN \"DIR\\NONE\" FOR INPUT AS #1", (Action<FixedHost>)(host => host.AddDirectory("DIR")), "Error 53 \n"],
    ["OPEN \"/NONE\" FOR INPUT AS #1", (Action<FixedHost>)(_ => { }), "Error 53 \n"],
    ["KILL \"LOCKED\"", (Action<FixedHost>)(host => { Add(host, "LOCKED", "x"); host.Deny("LOCKED"); }), "Error 75 \n"],
    ["NAME \"A\" AS \"LOCKED\"", (Action<FixedHost>)(host => { Add(host, "A", "x"); host.Deny("LOCKED"); }), "Error 75 \n"],
    ["NAME \"A\" AS \"B\"", (Action<FixedHost>)(host => { Add(host, "A", "x"); host.AddDirectory("D"); host.Deny("A"); }), "Error 75 \n"],
    // A character no byte holds does not encode: any other error.
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, CHR$(300): CLOSE", (Action<FixedHost>)(_ => { }), "Error 57 \n"],
  ];

  [TestCaseSource(nameof(_hostErrors))]
  public void HostError_IsPowerBasicsNumber(string program, Action<FixedHost> setup, string expected) {
    var (output, status, _) = Run(program + "\nPRINT \"after\"\n", setup);
    Assert.That((output, status), Is.EqualTo((expected, 3)));
  }

  [Test]
  public void Name_ReplacesTheFileOfTheNewName() {
    var (output, _, host) = Run("NAME \"A\" AS \"B\"\nPRINT \"done\"\n", host => { Add(host, "A", "new"); Add(host, "B", "old"); });
    Assert.That((output, host.Files.Keys.ToArray(), Content(host, "B")), Is.EqualTo(("done\n", new[] { "B" }, "new")));
  }

  [Test]
  public void Put_OfAnArrayFieldOfTwoDimensions_WritesTheFirstSubscriptFastest() {
    var (_, _, host) = Run("TYPE T\nm(1, 1) AS BYTE\nEND TYPE\nDIM t AS T\nt.m(1, 0) = 1\nt.m(0, 1) = 2\nr% = 1\nt.m(r%, r%) = 3\nOPEN \"X\" FOR BINARY AS #1\nPUT #1, , t\nCLOSE\n");
    Assert.That(host.Files["X"], Is.EqualTo(new byte[] { 0, 1, 2, 3 }));
  }

  [Test]
  public void Path_BackslashesAreTheHostsSlashes() {
    var (output, _, host) = Run("OPEN \"D\\X.TXT\" FOR OUTPUT AS #1\nPRINT #1, 1\nCLOSE\nOPEN \"D\\X.TXT\" FOR INPUT AS #1\nINPUT #1, a\nPRINT a\nKILL \"D\\Y\"\n", host => {
      host.AddDirectory("D");
      Add(host, "D/Y", "");
    });
    Assert.That((output, host.Files.Keys.ToArray()), Is.EqualTo((" 1 \n", new[] { "D/X.TXT" })));
  }

  [Test]
  public void Output_LongerThanTheBuffer_IsAppendedOnTheWay() {
    var (output, _, host) = Run("OPEN \"BIG\" FOR OUTPUT AS #1\nFOR i = 1 TO 1000\nPRINT #1, STRING$(18, 65)\nNEXT\nPRINT LOF(1)\nCLOSE\n");
    Assert.That((output, Content(host, "BIG").Length), Is.EqualTo((" 20000 \n", 20000)));
  }

  [Test]
  public void Append_ToAFileThatIsNotThere_CreatesIt() {
    var (output, _, host) = Run("OPEN \"NEW\" FOR APPEND AS #1\nPRINT LOF(1)\nPRINT #1, \"a\"\nCLOSE\n");
    Assert.That((output, Content(host, "NEW")), Is.EqualTo((" 0 \n", "a\r\n")));
  }

  [Test]
  public void End_ClosesTheFiles() {
    var structured = Run("OPEN \"A\" FOR OUTPUT AS #1\nPRINT #1, \"x\";\nIF 1 THEN END\nPRINT \"not\"\n");
    var flat = Run("OPEN \"A\" FOR OUTPUT AS #1\nPRINT #1, \"y\";\nGOTO done\nPRINT \"not\"\ndone:\n");
    var flatEnd = Run("OPEN \"A\" FOR OUTPUT AS #1\nPRINT #1, \"z\";\nGOTO done\ndone:\nEND\n");
    var main = Run("OPEN \"A\" FOR OUTPUT AS #1\nPRINT #1, \"w\";\n");
    Assert.That(new[] { Content(structured.Host, "A"), Content(flat.Host, "A"), Content(flatEnd.Host, "A"), Content(main.Host, "A") }, Is.EqualTo(new[] { "x", "y", "z", "w" }));
  }

  [Test]
  public void Program_WithoutFiles_DoesNotCloseThem()
    => Assert.That(Run("END\n").Output, Is.Empty);

  private static readonly object[][] _values = [
    // INPUT # truncates a number for an integer, as a C cast does, and keeps it for a real.
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"2.7,-2.7,2.7\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, i%, l&, s!: PRINT i%; l&; s!", " 2 -2  2.7 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"&HFF, x\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, i%, j%: PRINT i%; j%", " 255  0 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, STRING$(1100, 65): CLOSE: OPEN \"A\" FOR INPUT AS #1: LINE INPUT #1, a$: PRINT LEN(a$)", " 1100 \n"],
    // A quote never closed runs to the end of the file, its line ends kept; a tab in a field is dropped (PBC.EXE 3.50 under DOSBox-X).
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, CHR$(34); STRING$(1100, 65): CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$: PRINT LEN(a$)", " 1102 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"a\"; CHR$(9); \"b\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$: PRINT LEN(a$)", " 2 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, CHR$(34); \"a\"; CHR$(10); \"b\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$, b$: PRINT a$; b$", "Error 62 \n"],
    // WRITE to the screen ends its line, also where PRINT keeps a column.
    ["PRINT \"a\",: WRITE 1.5, -2: PRINT \"b\", \"c\"", "a             1.5,-2\nb             c\n"],
    // The bytes of numbers: little-endian two's complement, IEEE 754 for reals, zeros for missing bytes.
    ["PRINT CVQ(MKQ$(-1234567890123)); LEN(MKQ$(1)); CVQ(MKQ$(9223372036854775807))", "-1234567890123  8  9.22337203685478E+18 \n"],
    ["PRINT CVBYT(MKBYT$(200)); CVWRD(MKWRD$(60000)); CVDWD(MKDWD$(4000000000)); LEN(MKBYT$(1)); LEN(MKWRD$(1)); LEN(MKDWD$(1))", " 200  60000  4000000000  1  2  4 \n"],
    ["PRINT CVI(\"A\"); CVL(\"\"); CVI(CHR$(255) + CHR$(127)); CVI(CHR$(0) + CHR$(128)); CVL(MKL$(-2147483648)); CVQ(\"\")", " 65  0  32767 -32768 -2147483648  0 \n"],
    ["s$ = MKD$(1): FOR i = 1 TO 8: PRINT ASC(MID$(s$, i, 1)); : NEXT: PRINT CVS(\"\"); CVD(MKD$(1D300))", " 0  0  0  0  0  0  240  63  0  1E+300 \n"],
    // GET and PUT of every type of a record; a file opened without a mode is RANDOM, of records of 128.
    ["TYPE T\nb AS BYTE\nw AS WORD\nl AS LONG\nq AS QUAD\nf AS SINGLE\nd AS DOUBLE\ns AS STRING * 3\nEND TYPE\nDIM a AS T, c AS T\na.b = 255: a.w = 65535: a.l = -1: a.q = -2: a.f = -1.5: a.d = 1D300: a.s = \"abcd\"\nOPEN \"R\" AS #1\nPUT #1, 2, a\nGET #1, 2, c\nPRINT c.b; c.w; c.l; c.q; c.f; c.d; c.s; LOF(1)", " 255  65535 -1 -2 -1.5  1E+300 abc 158 \n"],
    ["OPEN \"R\" FOR OUTPUT AS #1: x% = 513: PUT #1, 3, x%: CLOSE: OPEN \"R\" FOR BINARY AS #1: PRINT LOF(1)", " 2 \n"],
    ["OPEN \"R\" FOR INPUT AS #1: x% = 513: PUT #1, 2, x%: GET #1, 2, y%: PRINT y%; LOF(1)", " 1027  4 \n"]
  ];

  [TestCaseSource(nameof(_values))]
  public void Program_PrintsWhatPowerBasicPrints(string program, string expected) {
    var (output, _, _) = Run(program + "\n", host => Add(host, "R", "\u0001\u0002\u0003\u0004"));
    Assert.That(output, Is.EqualTo(expected));
  }

  /// <summary>
  /// <c>PRINT #</c> and <c>WRITE #</c> end a line with a carriage return and a line feed, a trailing <c>;</c>
  /// or <c>,</c> ends none, and an empty <c>PRINT #</c> or <c>WRITE #</c> writes one (#4080). The bytes are
  /// those of PowerBASIC 3.50 PBC.EXE under DOSBox-X, the program unmodified but for <c>PRINT</c> going to a file.
  /// </summary>
  [Test]
  public void PrintAndWriteToAFile_EndALineWithCrLf()
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", "OPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"ab\"\nPRINT #1, \"cd\";\nPRINT #1, \"ef\",\nPRINT #1, \"gh\"\nWRITE #1, \"a\", 1\nPRINT #1,\nWRITE #1,\nPRINT #1, \"ij\"; 2\nPRINT #1, \"kl\", 3\nCLOSE #1\nOPEN \"F.TXT\" FOR BINARY AS #1\nPRINT \"LOF\"; LOF(1)\nGET$ #1, LOF(1), a$\nCLOSE #1\nFOR i = 1 TO LEN(a$)\nPRINT HEX$(ASC(MID$(a$, i, 1))); \" \";\nNEXT\nPRINT\nOPEN \"G.TXT\" FOR APPEND AS #1\nPRINT #1, \"x\"\nCLOSE #1\nOPEN \"G.TXT\" FOR BINARY AS #1\nPRINT \"LOFG\"; LOF(1)\nCLOSE #1\nPRINT \"END\"\n")),
      Is.EqualTo("LOF 59\n61 62 D A 63 64 65 66 20 20 20 20 20 20 20 20 20 20 67 68 D A 22 61 22 2C 31 D A D A D A 69 6A 20 32 20 D A 6B 6C 20 20 20 20 20 20 20 20 20 20 20 20 20 33 20 D A\nLOFG 3\nEND"));

  /// <summary>Boundaries (#4080): a line of 253, 254 and 255 bytes written by <c>PRINT #</c> reads back whole, its CR LF dropped.</summary>
  [TestCase(253, " 253 | 1 |")]
  [TestCase(254, " 254 | 1 |")]
  [TestCase(255, " 255 | 1 |")]
  public void ALineWrittenByPrint_ReadsBackWhole(int length, string expected)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", $"OPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$({length}, \"d\")\nPRINT #1, \"y\"\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nDO UNTIL EOF(1)\nLINE INPUT #1, a$\nPRINT LEN(a$); \"|\";\nLOOP\n")), Is.EqualTo(expected));

  /// <summary>
  /// Long lines and fields (#3993), as PowerBASIC 3.50 PBC.EXE reads them under DOSBox-X, the programs
  /// unmodified but for <c>PRINT</c> going to a file: a line or a field is read whole, however long, the file
  /// written with <c>PUT$</c>, a carriage return and a line feed after each line.
  /// </summary>
  [Test]
  public void LinesAndFields_AreReadWhole()
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", "e$ = CHR$(13) + CHR$(10)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, STRING$(300, \"a\") + e$ + \"y\" + e$ + STRING$(255, \"b\") + e$ + \"y\" + e$ + STRING$(256, \"c\") + e$ + \"y\" + e$ + STRING$(254, \"d\") + e$ + \"y\" + e$\nPUT$ #1, STRING$(300, \"e\") + \",z\" + e$ + \"  \" + STRING$(255, \"f\") + \",z\" + e$ + CHR$(34) + STRING$(300, \"g\") + CHR$(34) + \",z\" + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nFOR i = 1 TO 10\nLINE INPUT #1, a$\nPRINT \"L\"; LEN(a$); LEFT$(a$, 1)\nNEXT\nFOR i = 1 TO 9\nIF EOF(1) THEN EXIT FOR\nINPUT #1, b$\nPRINT \"F\"; LEN(b$); LEFT$(b$, 1)\nNEXT\nCLOSE #1\nPRINT \"END\"\n")),
      Is.EqualTo("L 300 a\nL 1 y\nL 255 b\nL 1 y\nL 256 c\nL 1 y\nL 254 d\nL 1 y\nL 302 e\nL 259\nF 300 g\nF 1 z\nEND"));

  /// <summary>
  /// A line ends at a carriage return, which takes the line feed after it along; a line feed elsewhere is part
  /// of the line. A field drops its tabs and line feeds and ends at a comma or a carriage return (#3993, PBC.EXE 3.50).
  /// </summary>
  [TestCase("e$ = CHR$(13) + CHR$(10)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, \"ab\" + CHR$(13) + \"cd\" + e$ + \"y\" + e$ + STRING$(254, \"d\") + e$ + \"w\" + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nFOR i = 1 TO 5\nIF EOF(1) THEN EXIT FOR\nLINE INPUT #1, a$\nPRINT \"L\"; LEN(a$); ASC(RIGHT$(CHR$(0) + a$, 1))\nNEXT\nCLOSE #1\nPRINT \"END\"\n", "L 2  98\nL 2  100\nL 1  121\nL 254  100\nL 1  119\nEND")]
  [TestCase("e$ = CHR$(13) + CHR$(10)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, \"a\" + CHR$(10) + \"b\" + e$ + \"c\" + CHR$(13) + CHR$(13) + CHR$(10) + \"d\" + CHR$(10) + CHR$(13) + \"e\" + e$\nCLOSE #1\nOPEN \"G.TXT\" FOR BINARY AS #1\nPUT$ #1, \"f\" + CHR$(10) + \"g,h\" + CHR$(13) + \"i\" + e$ + \"j\" + CHR$(9) + \"k \" + CHR$(9) + e$ + \"a\" + CHR$(10) + \"b\" + e$ + \"c\" + CHR$(13) + CHR$(13) + CHR$(10) + \"d\" + CHR$(10) + CHR$(13) + \"e\" + e$\nREM  + CHR$(10) + \"g,h\" + CHR$(13) + \"i\" + e$ + \"j\" + CHR$(9) + \"k \" + CHR$(9) + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nFOR i = 1 TO 9\nIF EOF(1) THEN EXIT FOR\nLINE INPUT #1, a$\nPRINT \"L\"; LEN(a$);\nFOR j = 1 TO LEN(a$): PRINT ASC(MID$(a$, j, 1)); : NEXT\nPRINT\nNEXT\nCLOSE #1\nOPEN \"G.TXT\" FOR INPUT AS #1\nDO UNTIL EOF(1)\nINPUT #1, a$\nPRINT \"F\"; LEN(a$);\nFOR j = 1 TO LEN(a$): PRINT ASC(MID$(a$, j, 1)); : NEXT\nPRINT\nLOOP\nCLOSE #1\nPRINT \"END\"\n", "L 3  97  10  98\nL 1  99\nL 0\nL 2  100  10\nL 1  101\nF 2  102  103\nF 1  104\nF 1  105\nF 3  106  107  32\nF 2  97  98\nF 1  99\nF 0\nF 1  100\nF 1  101\nEND")]
  public void ALine_EndsAtACarriageReturn(string program, string real)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", program)), Is.EqualTo(real));

  /// <summary>An empty or blank line is an empty field, and so is the rest of a line after a comma (#3993, PBC.EXE 3.50).</summary>
  [TestCase("e$ = CHR$(13) + CHR$(10)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, \"a\" + e$ + e$ + \"b\" + e$ + \"   \" + e$ + \"c\" + CHR$(10) + CHR$(10) + \"d\" + e$ + e$ + e$ + \"7\" + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nINPUT #1, x$, y$, z$\nPRINT \"[\"; x$; \"][\"; y$; \"][\"; z$; \"]\"\nINPUT #1, x$, n%\nPRINT \"[\"; x$; \"]\"; n%; EOF(1)\nCLOSE #1\nOPEN \"G.TXT\" FOR BINARY AS #1\nPUT$ #1, \"x\" + e$ + e$\nCLOSE #1\nOPEN \"G.TXT\" FOR INPUT AS #1\nINPUT #1, x$\nPRINT \"[\"; x$; \"]\"; EOF(1)\nON ERROR GOTO T\nINPUT #1, x$\nPRINT \"[\"; x$; \"]\"; EOF(1)\nPRINT \"END\"\nEND\nT:\nPRINT \"ERR\"; ERR\nRESUME NEXT\n", "[a][][b]\n[] 0  0\n[x] 0\n[]-1\nEND")]
  [TestCase("ON ERROR GOTO T\ne$ = CHR$(13) + CHR$(10)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, \"  \" + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\na$ = \"old\"\nINPUT #1, a$\nPRINT \"1[\"; a$; \"]\"; EOF(1)\nCLOSE #1\nOPEN \"G.TXT\" FOR BINARY AS #1\nPUT$ #1, \"a,\" + e$ + \"b\" + e$ + \"c\" + e$ + \" , \" + e$ + \"d\" + e$\nCLOSE #1\nOPEN \"G.TXT\" FOR INPUT AS #1\nINPUT #1, x$, y$\nPRINT \"2[\"; x$; \"][\"; y$; \"]\"\nINPUT #1, z$\nPRINT \"3[\"; z$; \"]\"\nINPUT #1, x$, y$\nPRINT \"4[\"; x$; \"][\"; y$; \"]\"\nCLOSE #1\nPRINT \"END\"\nEND\nT:\nPRINT \"ERR\"; ERR\nRESUME NEXT\n", "1[]-1\n2[a][]\n3[b]\n4[c][]\nEND")]
  public void AnEmptyLine_IsAnEmptyField(string program, string real)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", program)), Is.EqualTo(real));

  /// <summary>
  /// Boundary: a file that ends without a carriage return. A field of blanks alone at its end is empty, a quoted
  /// one may end with the file, before or after its closing quote, and the blanks after a quote may be the last bytes.
  /// </summary>
  [TestCase("\"a\" + e$ + \"  \"", "[a] 0\n[]-1")]
  [TestCase("\"a\" + e$ + CHR$(10)", "[a] 0\n[]-1")]
  [TestCase("\"a,\" + CHR$(9)", "[a] 0\n[]-1")]
  [TestCase("\"a,b\"", "[a] 0\n[b]-1")]
  [TestCase("\"a,\" + q$", "[a] 0\n[]-1")]
  [TestCase("\"a,\" + q$ + \"b\"", "[a] 0\n[b]-1")]
  [TestCase("\"a,\" + q$ + \"b\" + q$", "[a] 0\n[b]-1")]
  [TestCase("\"a,\" + q$ + \"b\" + q$ + \"  \"", "[a] 0\n[b]-1")]
  [TestCase("\"a,b\" + CHR$(13)", "[a] 0\n[b]-1")]
  public void AField_MayEndWithTheFile(string bytes, string expected)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", $"e$ = CHR$(13) + CHR$(10)\nq$ = CHR$(34)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, {bytes}\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nDO UNTIL EOF(1)\nINPUT #1, a$\nPRINT \"[\"; a$; \"]\"; EOF(1)\nLOOP\n")), Is.EqualTo(expected));

  /// <summary>
  /// A quoted field runs to its closing quote, across line ends, and takes the blanks and the comma or line end
  /// after it along; anything else after it is the next field. A quote inside a field without quotes is a
  /// character of it (#3993, PBC.EXE 3.50).
  /// </summary>
  [Test]
  public void AQuotedField_EndsAtItsClosingQuote()
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", "e$ = CHR$(13) + CHR$(10)\nq$ = CHR$(34)\nOPEN \"F.TXT\" FOR BINARY AS #1\nPUT$ #1, q$ + \"a\" + q$ + \",1\" + e$\nPUT$ #1, q$ + \"b\" + q$ + \"   ,2\" + e$\nPUT$ #1, q$ + \"c\" + q$ + \" tail,3\" + e$\nPUT$ #1, q$ + \"d\" + q$ + e$ + \"4\" + e$\nPUT$ #1, q$ + \"e\" + q$ + \"   \" + e$ + \"5\" + e$\nPUT$ #1, \"f\" + q$ + \"g\" + q$ + \",6\" + e$\nPUT$ #1, q$ + \"h, i\" + e$ + \"j\" + q$ + \",7\" + e$\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nDO UNTIL EOF(1)\nINPUT #1, a$\nPRINT \"[\"; a$; \"]\"\nLOOP\nCLOSE #1\nPRINT \"END\"\n")),
      Is.EqualTo("[a]\n[1]\n[b]\n[2]\n[c]\n[tail]\n[3]\n[d]\n[4]\n[e]\n[5]\n[f\"g\"]\n[6]\n[h, i\nj]\n[7]\nEND"));

  /// <summary>The keyboard keeps 252 characters of a line and drops the rest of it (#3993): 300 typed into PBC.EXE 3.50 under DOSBox-X give 252.</summary>
  [Test]
  public void ALineOfTheKeyboard_KeepsAtMost252Characters()
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", "LINE INPUT k$\nPRINT \"K\"; LEN(k$)\nLINE INPUT k$\nPRINT \"K\"; LEN(k$)\n", input: new string('h', 300) + "\r\nzz\r\n")),
      Is.EqualTo("K 252\nK 2"));

}
