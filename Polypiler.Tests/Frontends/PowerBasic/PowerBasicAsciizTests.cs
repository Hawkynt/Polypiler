using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>ASCIIZ * n</c> strings (#2358) on the IR interpreter: the characters before the first NUL, at
/// most n - 1 of them, in n bytes of a record. <c>tests/fixtures/powerbasic/programs/ASCIIZ.BAS</c>
/// checks them against PB-Compiler's x64 build.
/// </summary>
[TestFixture]
public sealed class PowerBasicAsciizTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private static void Refused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

  [TestCase("abcd", "[abcd] 4")]
  [TestCase("abcde", "[abcde] 5")]
  [TestCase("abcdef", "[abcde] 5")]
  [TestCase("abcdefgh", "[abcde] 5")]
  [TestCase("", "[] 0")]
  public void Constant_IsCutToOneCharacterLessThanItsBytes(string text, string expected)
    => Assert.That(Run($"DIM z AS ASCIIZ * 6\nz = \"{text}\"\nPRINT \"[\"; z; \"]\"; LEN(z)\n"), Is.EqualTo(expected));

  [TestCase("abcd", "[abcd] 4")]
  [TestCase("abcde", "[abcde] 5")]
  [TestCase("abcdef", "[abcde] 5")]
  [TestCase("", "[] 0")]
  public void Value_IsCutToOneCharacterLessThanItsBytes(string text, string expected)
    => Assert.That(Run($"DIM z AS ASCIIZ * 6\ns$ = \"{text}\"\nz = s$\nPRINT \"[\"; z; \"]\"; LEN(z)\n"), Is.EqualTo(expected));

  [Test]
  public void Constant_EndsAtItsFirstNul()
    => Assert.That(Run("DIM z AS ASCIIZ * 9\nz = \"ab\" + CHR$(0) + \"cd\"\nPRINT z; LEN(z)\n"), Is.EqualTo("ab 2"));

  [TestCase("CHR$(0) + \"x\"", "[] 0")]
  [TestCase("\"abc\" + CHR$(0)", "[abc] 3")]
  [TestCase("\"abcdefgh\" + CHR$(0)", "[abcd] 4")]
  public void Value_EndsAtItsFirstNul(string text, string expected)
    => Assert.That(Run($"DIM z AS ASCIIZ * 5\ns$ = {text}\nz = s$\nPRINT \"[\"; z; \"]\"; LEN(z)\n"), Is.EqualTo(expected));

  [Test]
  public void Variable_StartsEmpty_AndSizeOfIsItsBytes()
    => Assert.That(Run("DIM z AS ASCIIZ * 6\nPRINT \"[\"; z; \"]\"; LEN(z); SIZEOF(z)\n"), Is.EqualTo("[] 0  6"));

  [Test]
  public void Asciiz_IntoASmallerOne_IsCut()
    => Assert.That(Run("DIM a AS ASCIIZ * 9, b AS ASCIIZ * 4\na = \"abcdefgh\"\nb = a\nPRINT b; LEN(b)\n"), Is.EqualTo("abc 3"));

  [Test]
  public void Asciiz_IntoALargerOne_IsKept()
    => Assert.That(Run("DIM a AS ASCIIZ * 4, b AS ASCIIZ * 9\na = \"abcdefgh\"\nb = a\nPRINT b; LEN(b)\n"), Is.EqualTo("abc 3"));

  [Test]
  public void Field_TakesItsBytesInTheRecord() {
    const string program = "TYPE R\ntag AS ASCIIZ * 8\nn AS INTEGER\nEND TYPE\nDIM r AS R\nr.tag = \"ABC\" : r.n = 42\n"
      + "PRINT r.tag; LEN(r.tag); SIZEOF(r.tag); LEN(r); SIZEOF(R)\n";
    Assert.That(Run(program), Is.EqualTo("ABC 3  8  10  10"));
  }

  [Test]
  public void Field_IsWrittenWithNuls_AndReadToItsFirstNul() {
    const string program = "TYPE R\ntag AS ASCIIZ * 5\nn AS INTEGER\nEND TYPE\nDIM r AS R, q AS R\nr.tag = \"AB\" : r.n = 7\n"
      + "OPEN \"A.DAT\" FOR BINARY AS #1\nPUT #1, 1, r\nGET #1, 1, q\nSEEK #1, 0\nGET$ #1, 7, t$\nCLOSE #1\n"
      + "PRINT q.tag; LEN(q.tag); q.n\nFOR i% = 1 TO LEN(t$) : PRINT ASC(MID$(t$, i%, 1)); : NEXT\n";
    Assert.That(Run(program), Is.EqualTo("AB 2  7\n 65  66  0  0  0  7  0"));
  }

  [Test]
  public void Field_ReadFromBytesWithoutANul_KeepsAllItsBytes() {
    const string program = "TYPE R\ntag AS ASCIIZ * 4\nEND TYPE\nDIM q AS R\n"
      + "OPEN \"A.DAT\" FOR BINARY AS #1\nPUT$ #1, \"WXYZ\"\nGET #1, 1, q\nCLOSE #1\nPRINT q.tag; LEN(q.tag)\n";
    Assert.That(Run(program), Is.EqualTo("WXYZ 4"));
  }

  [Test]
  public void Variable_PassedToAStringParameter_IsACopy() {
    const string program = "DIM z AS ASCIIZ * 6\nz = \"abc\"\nShow z\nPRINT z\nSUB Show (x AS STRING)\nPRINT x; LEN(x)\nx = \"changed\"\nEND SUB\n";
    Assert.That(Run(program), Is.EqualTo("abc 3\nabc"));
  }

  [Test]
  public void Variable_AssignedToANumber_IsATypeMismatch()
    => Refused("DIM z AS ASCIIZ * 6\nx% = z\n", "PLY1202", "type mismatch: a ASCIIZ * 6 is assigned to a INTEGER");

  [TestCase("0", "an ASCIIZ string of 0 bytes")]
  [TestCase("32768", "an ASCIIZ string of 32768 bytes")]
  public void Size_OutsideOneTo32767_IsRefused(string size, string message)
    => Refused($"DIM z AS ASCIIZ * {size}\n", "PLY1202", message);

  [TestCase("1", "[] 0")]
  [TestCase("32767", "[ab] 2")]
  public void Size_AtItsLimits_IsTaken(string size, string expected)
    => Assert.That(Run($"DIM z AS ASCIIZ * {size}\nz = \"ab\"\nPRINT \"[\"; z; \"]\"; LEN(z)\n"), Is.EqualTo(expected));

}
