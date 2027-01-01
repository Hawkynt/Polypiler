using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.CSharp.Printing;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// #1996, ADR 0011 decision 5: C#'s <c>char</c> (<c>u16'Char</c>) is written as <c>char</c>, not as
/// <c>ushort</c>, in declarations, constants, retags and the string operations, and a translation from
/// C# to C# keeps every <c>char</c> of the source a <c>char</c>.
/// </summary>
[TestFixture]
public sealed class CSharpCharEmitTests {

  private static readonly IrType Char = IrType.U16.As(IrLogicalType.Char);

  private static IrModule Import(string methods) => PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods));

  private static string Emit(IrModule module) => LegalizedCSharp.Emit(module).Single().Content;

  private static object? Run(string methods, params object[] arguments)
    => GeneratedCSharp.Compile(Emit(Import(methods)), checkOverflow: false).Method("F").Invoke(null, arguments);

  [Test]
  public void ATranslationFromCSharp_KeepsEveryChar() {
    var text = Emit(Import("public static char F(char c, char[] a) { char[] b = new char[a.Length + 1]; b[0] = c; return a.Length > 0 ? a[0] : b[0]; }"));
    Assert.That((text.Contains("char F(char c, char[] a)"), text.Contains("new char["), text.Contains("ushort")), Is.EqualTo((true, true, false)), text);
  }

  [Test]
  public void AUShort_StaysAUShort()
    => Assert.That(Emit(Import("public static ushort F(ushort u) => u;")), Does.Contain("ushort F(ushort u)"));

  [TestCase("public static char F(char c) => c;", 'z', 'z')]
  [TestCase("public static char F(char c) => (char)(c + 1);", 'a', 'b')]
  [TestCase("public static char F(char c) => (char)(c + 1);", '￿', '\0')]
  [TestCase("public static char F(char c) => c == 'q' ? '\\'' : '\\\\';", 'q', '\'')]
  [TestCase("public static char F(char c) => c == 'q' ? '\\'' : '\\\\';", 'r', '\\')]
  [TestCase("public static char F(char c) => c == 'q' ? '\\0' : '\\u00e9';", 'r', 'é')]
  [TestCase("public static char F(char c) { ushort u = c; return (char)(u ^ 32); }", 'a', 'A')]
  [TestCase("public static char F(char c) => \"hello\"[c - 'a'];", 'b', 'e')]
  [TestCase("public static char F(char c) { char last = c; foreach (char x in \"xyz\") last = x; return last; }", 'a', 'z')]
  [TestCase("public static char F(char c) => \"abc\".ToCharArray()[2];", 'a', 'c')]
  public void TheCompiledChar_IsTheSourcesChar(string methods, char argument, char expected)
    => Assert.That(Run(methods, argument), Is.EqualTo(expected));

  [TestCase("public static string F(char c) => new string(new[] { c, c });", 'x', "xx")]
  [TestCase("public static string F(char c) => new string(\"abcd\".ToCharArray(), 1, 2);", 'x', "bc")]
  [TestCase("public static string F(char c) => c.ToString() + \"!\";", 'x', "x!")]
  [TestCase("public static string F(char c) => new string(c, 3);", 'y', "yyy")]
  public void TheStringsOfChars_AreTheSources(string methods, char argument, string expected)
    => Assert.That(Run(methods, argument), Is.EqualTo(expected));

  [TestCase('a', "'a'")]
  [TestCase('\'', "'\\''")]
  [TestCase('\\', "'\\\\'")]
  [TestCase('"', "'\\\"'")]
  [TestCase('\0', "'\\u0000'")]
  [TestCase('é', "'\\u00E9'")]
  public void ACharLiteral_IsPrintedAsCSharpReadsIt(char value, string text) {
    var printed = CSharpPrinter.Print(new CsCharLiteral(value), CSharpProfile.Net100);
    Assert.That((printed, ((CsCharLiteral)CSharpSyntaxReader.Expression(printed)).Value), Is.EqualTo((text, value)));
  }

  private static string Converted(IrType to, IrType from) {
    var parameter = new IrLocal("a", from);
    var module = new IrModule("M", [new IrFunction("F", true, to, [parameter], [], new IrBlock([new IrReturn(new IrConvert(to, new IrLocalRef(parameter)))]))]);
    return EmittedCSharp.Body(Emit(module)).Single();
  }

  [Test]
  public void ARetagToAChar_IsACast() => Assert.That(Converted(Char, IrType.U16), Is.EqualTo("return (char)a;"));

  [Test]
  public void ARetagFromAChar_IsACast() => Assert.That(Converted(IrType.U16, Char), Is.EqualTo("return (ushort)a;"));

  [Test]
  public void AnotherRetag_ChangesNoBit()
    => Assert.That(Converted(IrType.I64.As(IrLogicalType.Currency), IrType.I64), Is.EqualTo("return a;"));

  [Test]
  public void ACharConstant_IsACharLiteral() {
    var module = new IrModule("M", [new IrFunction("F", true, Char, [], [], new IrBlock([new IrReturn(new IrConst(Char, 'a'))]))]);
    Assert.That(EmittedCSharp.Body(Emit(module)).Single(), Is.EqualTo("return 'a';"));
  }

}
