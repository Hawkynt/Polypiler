using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// #1996, ADR 0011: C#'s <c>char</c> is the logical type <c>u16'Char</c>, kept apart from <c>ushort</c>
/// in every place a module stores one, computed on its representation, and taken by the string
/// operations as the code unit it is.
/// </summary>
[TestFixture]
public sealed class CSharpCharLogicalTypeTests {

  private static readonly IrType Char = IrType.U16.As(IrLogicalType.Char);

  private static IrModule Import(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static long Run(string source, params object[] arguments) => Convert.ToInt64(IrInterpreter.Call(Import(source), "F", arguments), System.Globalization.CultureInfo.InvariantCulture);

  [Test]
  public void EveryPlace_CarriesTheLogicalType() {
    const string Source = "public struct P { public char C; public ushort U; } "
      + "public static class K { static readonly char[] T = { 'a', 'b' }; "
      + "public static char G(char c, char[] a, P p) { char l = c; a[0] = l; p.C = a[0]; return p.C; } }";
    var module = Import(Source);
    var function = module.Functions.Single(item => item.Name == "G");
    var record = module.Types.OfType<IrStructType>().Single();
    Assert.That((function.ReturnType, function.Parameters[0].Type, function.Parameters[1].Type, function.Locals.Single(local => local.Name.StartsWith('l')).Type),
      Is.EqualTo((Char, Char, IrType.Array(Char), Char)));
    Assert.That(record.Fields.Select(field => field.Type), Is.EqualTo(new[] { Char, IrType.U16 }));
    Assert.That(module.Constants.Single().Type, Is.EqualTo(IrType.Array(Char)));
  }

  [Test]
  public void AUShort_StaysUntagged()
    => Assert.That(Import("public static class K { public static ushort F(ushort u) => u; }").Functions.Single().ReturnType, Is.EqualTo(IrType.U16));

  [TestCase("public static class K { public static char F(string s, int i) => s[i]; }")]
  [TestCase("public static class K { public static char F(string s, int i) { char last = 'x'; foreach (char c in s) last = c; return last; } }")]
  [TestCase("public static class K { public static char F(string s, int i) => s.ToCharArray()[i]; }")]
  public void ACodeUnitOfAString_IsAChar(string source)
    => Assert.That(Import(source).Functions.Single().ReturnType, Is.EqualTo(Char));

  [TestCase("public static class K { public static int F(char c) => c + 1; }", 'a', 98L)]
  [TestCase("public static class K { public static int F(char c) => c - 'a'; }", 'd', 3L)]
  [TestCase("public static class K { public static int F(char c) { char d = (char)(c + 1); return d; } }", 'y', 122L)]
  [TestCase("public static class K { public static int F(char c) { ushort u = c; return u; } }", '￿', 65535L)]
  [TestCase("public static class K { public static int F(char c) => (char)(c + 1); }", '￿', 0L)]
  [TestCase("public static class K { public static int F(char c) => c == 'q' ? 1 : 0; }", 'q', 1L)]
  public void TheArithmetic_ComputesOnTheRepresentation(string source, char argument, long expected)
    => Assert.That(Run(source, argument), Is.EqualTo(expected));

  [TestCase("public static class K { public static int F(string s, char c) => s.IndexOf(c); }", 2L)]
  [TestCase("public static class K { public static int F(string s, char c) => s.Contains(c) ? 1 : 0; }", 1L)]
  [TestCase("public static class K { public static int F(string s, char c) => s.Split(c).Length; }", 2L)]
  [TestCase("public static class K { public static int F(string s, char c) => (c.ToString() + s).Length; }", 5L)]
  [TestCase("public static class K { public static int F(string s, char c) => new string(c, 3).Length; }", 3L)]
  [TestCase("public static class K { public static int F(string s, char c) => new string(s.ToCharArray()).Length; }", 4L)]
  public void AStringOperation_TakesACharAsItsCodeUnit(string source, long expected)
    => Assert.That(Run(source, "abcd", 'c'), Is.EqualTo(expected));

  private static IrModule Module(IrType local, IrExpr value) {
    var variable = new IrLocal("x", local);
    return new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [variable], new IrBlock([new IrDeclare(variable, value), new IrReturn(null)]))]);
  }

  [Test]
  public void AnImplicitChangeOfLogicalType_IsAVerifierError()
    => Assert.That(IrVerifier.Verify(Module(Char, new IrConst(IrType.U16, 97))).Select(problem => problem.Message), Has.Some.Contains("ill-typed IR"));

  [Test]
  public void AnImplicitDropOfTheTag_IsAVerifierError()
    => Assert.That(IrVerifier.Verify(Module(IrType.U16, new IrConst(Char, 97))), Is.Not.Empty);

  [Test]
  public void AnExplicitRetag_IsAccepted()
    => Assert.That(IrVerifier.Verify(Module(Char, new IrConvert(Char, new IrConst(IrType.U16, 97)))), Is.Empty);

  /// <summary>Only a character is a code unit: a <c>Currency</c> is not a string operation's operand.</summary>
  [Test]
  public void AnotherTag_IsNoCodeUnit()
    => Assert.That(IrOperators.Accepts(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [IrType.U16.As(IrLogicalType.Currency)]), Is.False);

  [Test]
  public void AnArrayOfCharacters_IsAnArrayOfCodeUnits()
    => Assert.That((IrOperators.Accepts(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [IrType.Array(Char)]),
      IrOperators.Accepts(IrIntrinsicOp.StrToCodeUnits, IrType.Array(Char), [IrType.String])), Is.EqualTo((true, true)));

}
