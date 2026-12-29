using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Async functions in Go (#3725).</summary>
[TestFixture]
public sealed class AsyncTests {

  private const string Functions = """
    private static int g;
    private static int Next() { g = g + 1; return g; }
    private static async Task<int> Low(int x) { await Task.CompletedTask; while (x > 9) x -= 9; return x; }
    private static async Task<int> May(int x) { await Task.CompletedTask; if (x < 0) throw new Exception("n"); return x; }
    private static async Task<int> Both(int x, int y) { while (y > x) y -= 9; if (y < 0) throw new Exception("n"); return await Low(y); }
    private static async Task Check(int x) { await Task.CompletedTask; if (x < 0) throw new Exception("n"); }
    """;

  private static GoTranslation Translated(string member) => GoFixtures.Translate(PrototypeFixture.Import("S.cs", $"using System; using System.Threading.Tasks; public static class S {{ {Functions} {member} }}"));

  private static string Emitted(string member) {
    var translation = Translated(member);
    Assert.That(translation.Problems, Is.Empty);
    var text = string.Join("\n", translation.Files!.Select(file => file.Content));
    return text[text.IndexOf("func F(", System.StringComparison.Ordinal)..];
  }

  [TestCase("public static async Task<int> F(int n) => await Low(n) + 1;", "func F(n int32) int32 {\n\treturn low(n) + 1\n}", TestName = "AnAwaitedCall_IsACall")]
  [TestCase("public static async ValueTask<int> F(int n) => await May(n).ConfigureAwait(false);", "func F(n int32) int32 {\n\treturn may(n)\n}", TestName = "AValueTask_IsNoOther")]
  [TestCase("public static async Task F(int n) { await Check(n); await Task.CompletedTask; }", "func F(n int32) {\n\tcheck(n)\n}", TestName = "ACompletedTask_IsNothing")]
  [TestCase("public static async Task<int> F(int n) => await Task.FromResult(n) * 3;", "return n * 3", TestName = "ATaskFromAResult_IsTheResult")]
  [TestCase("public static async Task<int[]> F(int a, int b) => await Task.WhenAll(Low(a), Low(b));", "return []int32{low(a), low(b)}", TestName = "WhenAll_IsTheArrayOfTheCalls")]
  [TestCase("public static async Task<int[]> F(int a, int b) => await Task.WhenAll(May(a), May(b + 1));", "return []int32{may(a), may(b + 1)}", TestName = "WhenAll_OfCallsThatMayFault_NeedsNoVariables")]
  [TestCase("public static async Task F(int a, int b) { await Task.WhenAll(Check(a), Check(b)); }", "{\n\tcheck(a)\n\tcheck(b)\n}", TestName = "WhenAll_WithoutResults_IsTheCalls")]
  public void AnAsyncFunction(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  /// <summary>Only an argument that may trap behind a call that may fault stands in front of the calls, and with it every other that may.</summary>
  [TestCase("public static async Task<int[]> F(int[] a) => await Task.WhenAll(May(a[0]), May(a[1]));", 2)]
  [TestCase("public static async Task<int[]> F(int[] a) => await Task.WhenAll(Low(3), May(4), May(a[1]));", 1)]
  [TestCase("public static async Task<int[]> F(int[] a) => await Task.WhenAll(Low(a[0]), May(a[1]));", 0)]
  [TestCase("public static async Task<int[]> F(int[] a) => await Task.WhenAll(May(a[0]));", 0)]
  [TestCase("public static async Task<int[]> F(int[] a, int n) => await Task.WhenAll(May(n), May(n++));", 2)]
  public void TheArgumentsOfWhenAll(string member, int inFront) {
    var body = Emitted(member);
    Assert.That(System.Text.RegularExpressions.Regex.Matches(body, @"(?m)^\targument\d+ := "), Has.Count.EqualTo(inFront), body);
  }

  [Test]
  public void AnArgumentInFront_TakesAFreeName()
    => Assert.That(Emitted("public static async Task<int[]> F(int[] a, int argument1) { var argument2 = argument1 * a[0]; return await Task.WhenAll(May(argument2), May(a[argument1])); }"),
      Does.Contain("argument3 := a[argument1]\n\treturn []int32{may(argument2), may(argument3)}"));

  [TestCase("public static async Task<int[]> F(int n) => await Task.WhenAll(May(n), May(Next()));")]
  [TestCase("public static async Task<int[]> F(int n) => await Task.WhenAll(May(n), May(g++));")]
  [TestCase("public static async Task<int[]> F(int n, Func<int> f) => await Task.WhenAll(May(n), May(f()));")]
  public void AWriteBehindACallThatMayFault_IsRefused(string member)
    => Assert.That(Translated(member).Problems, Has.Some.Contains("PLY2170").And.Some.Contains("'async'"));

  [TestCase("public static async Task<int[]> F(int n) => await Task.WhenAll(Low(n), May(Next()));")]
  [TestCase("public static async Task<int[]> F(int n) => await Task.WhenAll(May(Next()), May(n));")]
  public void AWriteBehindACallThatCannotFault_IsMadeInPlace(string member) => Assert.That(Emitted(member), Does.Contain("may(next())"));

  /// <summary>An argument reads a global before another argument of the same <c>WhenAll</c> writes it.</summary>
  [Test]
  public void AnArgumentAnotherOneWrites_IsReadFirst()
    => Assert.That(Emitted("private static async Task<int> Two(int x, int y) { if (x > y) throw new Exception(\"n\"); return await Low(x); } public static async Task<int[]> F(int[] a) => await Task.WhenAll(Two(g, Next()), Low(a[0]));"),
      Does.Contain("argument1 := g\n\targument2 := next()\n\targument3 := a[0]\n\treturn []int32{two(argument1, argument2), low(argument3)}"));

  [TestCase("public static async Task<int[]> F(int[] a) => await Task.WhenAll(May(g), May(a[0]));", "may(g), may(argument1)", TestName = "AGlobalNoArgumentWrites_IsReadInPlace")]
  [TestCase("public static async Task<int[]> F(int n) => await Task.WhenAll(Both(3, n), May(n++));", "both(3, argument1), may(argument", TestName = "AConstant_StandsInTheCall")]
  public void AnArgumentInPlace(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [Test]
  public void TheStatementsOfABlockValue_AreLowered() {
    var n = new IrLocal("n", IrType.I32);
    var kept = new IrLocal("kept", IrType.I32);
    var again = new IrAwait(new IrCall("f", IrType.Async(IrType.I32), [new IrLocalRef(n)]));
    var value = new IrBlockValue(new([new IrDeclare(kept, again)]), new IrBinary(IrBinaryOp.Add, new IrLocalRef(kept), again));
    var lowered = GoAsyncFunctions.Lower(new IrModule("M", [new IrFunction("f", true, IrType.Async(IrType.I32), [n], [kept], new([new IrReturn(value)]))]));
    Assert.That(lowered.Functions[0].ReturnType, Is.EqualTo(IrType.I32));
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrAwait>(), Is.Empty);
    Assert.That(IrTree.Nodes(lowered.Functions[0].Body).OfType<IrCall>().Select(call => call.Type), Is.EqualTo(new[] { IrType.I32, IrType.I32 }));
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
  }

  [Test]
  public void AModuleWithoutAsyncFunctions_IsLeftAsItIs() {
    var module = PrototypeFixture.Import("S.cs", "public static class S { public static int F(int n) => n; }");
    Assert.That(GoAsyncFunctions.Lower(module), Is.SameAs(module));
  }

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreOrdinaryFunctions(string profile) {
    foreach (var module in new[] { PrototypeFixture.Import("Staged.cs", GoAsyncCases.Source), AsyncFixtures.Imported(), AsyncFixtures.ImportedScript() }) {
      var translation = GoFixtures.Translate(module, GoProfile.Parse(profile));
      Assert.That(translation.Problems, Is.Empty);
      Assert.That(translation.Module!.Functions.Where(function => function.IsAsync), Is.Empty);
    }
  }

}
