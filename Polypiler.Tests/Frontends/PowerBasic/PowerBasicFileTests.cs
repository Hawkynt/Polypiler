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
    ["OPEN \"A\" FOR BINARY AS #1: GET #1, -1, a%: PRINT a%; LOC(1)", " 0  0 \nafter\n", null],
    ["OPEN \"A\" FOR OUTPUT AS #1: CLOSE: NAME \"A\" AS \"A\": PRINT LOF(0)", "Error 52 \n", 3],
    ["KILL \"NONE\"", "Error 53 \n", 3],
    ["KILL \"D\\NONE\"", "Error 76 \n", 3],
    ["OPEN \"NODIR\\A\" FOR OUTPUT AS #1", "Error 76 \n", 3],
    ["FOR i = 1 TO 16: OPEN \"F\" + STR$(i) FOR OUTPUT AS FREEFILE: NEXT", "Error 67 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"x\": PRINT EOF(1); LOF(1): OPEN \"NONE\" FOR INPUT AS #2", "-1  3 \nError 53 \n", 3],
    ["NAME \"NONE\" AS \"B\"", "Error 53 \n", 3],
    ["OPEN \"A\" FOR OUTPUT AS #1: PUT$ #1, \"x\": GET$ #1, 1, a$: PRINT \"[\"; a$; \"]\"", "[]\nafter\n", null],
    ["OPEN \"A\" FOR OUTPUT AS #1: SEEK #1, 5: PUT$ #1, \"x\": PRINT SEEK(1)", " 1 \nafter\n", null]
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
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, STRING$(1100, 65): CLOSE: OPEN \"A\" FOR INPUT AS #1: LINE INPUT #1, a$: PRINT LEN(a$)", " 1024 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, CHR$(34); STRING$(1100, 65): CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$: PRINT LEN(a$)", " 1024 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"  \": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$: PRINT \"[\"; a$; \"]\"; EOF(1)", "[]-1 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, \"a\"; CHR$(9); \"b\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$: PRINT LEN(a$)", " 3 \n"],
    ["OPEN \"A\" FOR OUTPUT AS #1: PRINT #1, CHR$(34); \"a\"; CHR$(10); \"b\": CLOSE: OPEN \"A\" FOR INPUT AS #1: INPUT #1, a$, b$: PRINT a$; b$", "ab\n"],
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

}
