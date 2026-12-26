using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The copies on <c>long</c> of functions that others than the module can call too (#3400). The oracles are the
/// interpreter on the module before the pass, <c>ulong</c> and <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordCopiesTests {

  /// <summary>An exported mixer, and one that reads the high half of what it is given.</summary>
  private const string Exported = JvmWordsTests.Helpers + """
    /** @param {bigint} v @returns {bigint} */
    export function mix(v) { let word = v; word = ((word ^ (word >> 30n)) * 0xBF58476D1CE4E5B9n) & M; word = word ^ (word >> 27n); return word; }
    /** @param {bigint} v @returns {bigint} */
    export function high(v) { let half = v; half = half >> 64n; return half - 1n; }

    """;

  private const ulong Factor = 0xBF58476D1CE4E5B9;

  private static string[] Names(IrModule module) => [.. module.Functions.Select(function => function.Name)];

  private static string[] Calls(IrModule module, string function)
    => [.. IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function).Distinct()];

  /// <summary>Test design 1 and 2: java against the same steps in <c>ulong</c>, and what others give the exported function.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AnExportedMixer_IsCalledOnWords(string profile) {
    static ulong Mix(ulong v) {
      var word = unchecked((v ^ (v >> 30)) * Factor);
      return word ^ (word >> 27);
    }

    static BigInteger Whole(BigInteger v) {
      var word = ((v ^ (v >> 30)) * Factor) & ulong.MaxValue;
      return word ^ (word >> 27);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Exported + "export function f(n) { let z = BigInt(n); for (let i = 0; i < 5; i++) z = mix((z + 0x9E3779B97F4A7C15n) & M); return z.toString(); }");
    var words = Same(module);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "mix$word", "mix$word.v", "mix$word.word", "f.z" }));
    Assert.That(Of(words, IrType.BigInt), Is.SupersetOf(new[] { "mix", "mix.v" }));
    Assert.That(words.Functions.Where(function => function.IsPublic).Select(function => function.Name), Is.EqualTo(module.Functions.Where(function => function.IsPublic).Select(function => function.Name)));

    BigInteger[] given = [-1, 0, ulong.MaxValue, BigInteger.One << 64, (BigInteger.One << 64) + 5, BigInteger.One << 128];
    var expected = Enumerable.Range(0, 200).Select(n => Enumerable.Range(0, 5).Aggregate((ulong)n, (z, _) => Mix(unchecked(z + 0x9E3779B97F4A7C15))).ToString(CultureInfo.InvariantCulture))
      .Concat(given.Select(v => Whole(v).ToString(CultureInfo.InvariantCulture)));
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target), $$"""
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 200; n++) System.out.println(Words.f(n));
          for (String v : new String[] { {{string.Join(", ", given.Select(v => $"\"{v}\""))}} }) System.out.println(Words.mix(new java.math.BigInteger(v)));
        }
      }
      """).Split('\n'), Is.EqualTo(expected));
  }

  /// <summary>Test design 3: a function of as many nodes as the limit has a copy, one of one more has none.</summary>
  [TestCase(0, true)]
  [TestCase(1, false)]
  public void ALargeFunction_HasNoCopy(int more, bool isCopied) {
    var (v, z) = (L("v", IrType.BigInt), L("z", IrType.BigInt));
    IrExpr Step(IrExpr value) => new IrUnary(IrUnaryOp.BitNot, value);
    IrFunction Mix(int steps) {
      IrExpr value = R(z);
      for (var step = 0; step < steps; ++step)
        value = Step(value);
      return Function("mix", IrType.BigInt, [v], [new IrDeclare(z, R(v)), new IrReturn(Bin(IrBinaryOp.And, value, new IrBigConst(ulong.MaxValue)))]);
    }

    var steps = JvmWords.CopyLimit - IrTree.Nodes(Mix(0).Body).Count() + more;
    Assert.That(IrTree.Nodes(Mix(steps).Body).Count(), Is.EqualTo(JvmWords.CopyLimit + more));
    var words = Same(new IrModule("Words", [Mix(steps), Function("f", IrType.BigInt, [L("n", IrType.I32)], [new IrReturn(Bin(IrBinaryOp.Add, new IrCall("mix", IrType.BigInt, [new IrBigConst(5)]), new IrBigConst(0)))])]));
    Assert.That(Names(words).Contains("mix$word"), Is.EqualTo(isCopied));
  }

  /// <summary>Test design 4 to 9: what has a copy, and what has none; each keeps the values and exceptions of the interpreter.</summary>
  [TestCase("", "return mix(BigInt(n) & M).toString();", "mix$word")]
  [TestCase("", "return high(BigInt(n) << 70n).toString();", "")]
  [TestCase("", "return mix(high(BigInt(n) << 70n)).toString();", "")]
  [TestCase("/** @param {bigint} v @param {number} n @returns {bigint} */ export function again(v, n) { return n > 0 ? again((v * 3n + 1n) & M, n - 1) : v; }", "return again(BigInt(n) & M, 5).toString();", "again$word")]
  [TestCase("/** @param {bigint} v @param {number} n @returns {bigint} */ export function ping(v, n) { return n > 0 ? pong((v * 3n) & M, n - 1) : v; } /** @param {bigint} v @param {number} n @returns {bigint} */ export function pong(v, n) { return n > 0 ? ping((v + 7n) & M, n - 1) : v; }", "return ping(BigInt(n) & M, 5).toString() + pong(3n, 2).toString();", "ping$word pong$word")]
  [TestCase("", "const w = [1n, 1n << 80n].map(mix); return w[1].toString() + mix(BigInt(n) & M).toString();", "mix$word")]
  [TestCase("class Mixer { constructor() { this.count = 0; } /** @param {bigint} v @returns {bigint} */ step(v) { this.count++; return (v * 3n) & M; } }", "const mixer = new Mixer(); return mixer.step(BigInt(n)).toString() + mixer.count;", "")]
  [TestCase("export function plain(n) { let m = n; m = m * 2; return m; }", "return plain(n).toString() + (BigInt(n) * 3n).toString();", "")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ export function first(v) { let word = v & M; word = word ^ (word >> 3n); return word; } const START = first(77n);", "return (START * BigInt(n)).toString();", "")]
  [TestCase("", "return (BigInt(n) * 3n).toString();", "")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ export function strict(v) { if (v > 5n) throw new Error('large'); return (v * 3n) & M; }", "try { return strict(BigInt(n) & M).toString(); } catch (e) { return e.message; }", "strict$word")]
  [TestCase("/** @param {bigint} v @returns {bigint} */ export function strict(v) { let word = v; if (word > 5n) throw new Error('large'); return (word * 3n) & M; }", "return strict(BigInt(n) & M).toString();", "strict$word")]
  public void AnExportedFunction_HasACopyWhereItIsGivenWords(string functions, string body, string copies) {
    var words = Same(Script(Exported + functions + $"\nexport function f(n) {{ {body} }}"));
    Assert.That(Names(words).Where(name => name.Contains("$word", StringComparison.Ordinal)), Is.EquivalentTo(copies.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
  }

  /// <summary>
  /// Test design 14: a step on an array, given elements of another one, computes on <c>long</c> already and makes the
  /// numbers it stores in either case: a copy would only be longer. One given what was just computed saves that number,
  /// and where every call has a copy the array itself is one of <c>long</c> (#3420).
  /// </summary>
  [TestCase("element", false, false)]
  [TestCase("constant", false, false)]
  [TestCase("computed", false, true)]
  [TestCase("number", false, true)]
  [TestCase("element", true, true)]
  [TestCase("constant", true, true)]
  [TestCase("computed", true, true)]
  public void ACopyThatSavesNoNumber_IsDropped(string argument, bool isThroughAnother, bool isCopied) {
    var array = IrType.Array(IrType.BigInt);
    var (n, w, x) = (L("n", IrType.I32), L("w", array), L("x", IrType.BigInt));
    var mask = new IrBigConst(ulong.MaxValue);
    IrExpr Element(int index) => new IrArrayLoad(R(w), I(index));
    IrExpr Next(IrExpr value) => new IrCall("step", IrType.BigInt, [R(w), value]);
    IrExpr given = argument switch {
      "element" => Element(1),
      "constant" => mask,
      "computed" => Bin(IrBinaryOp.And, Bin(IrBinaryOp.Multiply, Element(1), new IrBigConst(3)), mask),
      _ => Bin(IrBinaryOp.And, new IrConvert(IrType.BigInt, R(n)), mask)
    };
    // The array is no parameter of an exported function, whose caller could put any number into it.
    var words = Same(new IrModule("Words", [
      Function("f", IrType.BigInt, [n], [
        new IrDeclare(w, new IrNewArray(array, I(2))),
        new IrStore(R(w), I(0), new IrBigConst(5)),
        new IrStore(R(w), I(1), new IrBigConst(ulong.MaxValue - 6)),
        new IrStore(R(w), I(0), isThroughAnother ? new IrCall("through", IrType.BigInt, [R(w), given]) : Next(given)),
        new IrReturn(Bin(IrBinaryOp.Add, Next(Element(0)), Element(0)))
      ]),
      Function("step", false, IrType.BigInt, [w, x], new IrStore(R(w), I(0), Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add, Element(0), R(x)), mask)), new IrReturn(Element(1))),
      Function("through", false, IrType.BigInt, [w, x], new IrStore(R(w), I(1), Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add, Element(0), R(x)), mask)), new IrReturn(Next(R(x)))),
      Function("others", false, IrType.Void, [], new IrExprStmt(new IrFunctionRef(IrType.Function(IrType.BigInt, array, IrType.BigInt), "step")), new IrExprStmt(new IrFunctionRef(IrType.Function(IrType.BigInt, array, IrType.BigInt), "through")), new IrReturn(null))
    ]));
    Assert.That(Names(words).Any(name => name.Contains("$word", StringComparison.Ordinal)), Is.EqualTo(isCopied));
  }

  /// <summary>Test design 5: the original calls itself, as nobody knows what it is given.</summary>
  [Test]
  public void AnExportedFunctionThatCallsItself_StaysWithItself() {
    var words = Same(Script(JvmWordsTests.Helpers + """
      /** @param {bigint} v @param {number} n @returns {bigint} */
      export function again(v, n) { return n > 0 ? again(v >> 1n, n - 1) : v; }
      export function f(n) { return again(BigInt(n) & M, 5).toString(); }
      """));
    Assert.That(Calls(words, "again"), Is.EqualTo(new[] { "again" }));
    Assert.That(Calls(words, "again$word"), Is.EqualTo(new[] { "again$word" }));
    Assert.That(Calls(words, "f"), Does.Contain("again$word").And.Not.Contain("again"));
    Assert.That(Called(words, "again", BigInteger.One << 70, 5.0), Is.EqualTo((BigInteger.One << 65).ToString(CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 10: a function of the file has the name of the copy already.</summary>
  [Test]
  public void ANameThatIsTaken_StaysWithItsFunction() {
    var module = Script(Exported + "export function f(n) { return mix(BigInt(n) & M).toString(); }");
    var words = Same(module with { Functions = [Function("mix$word", IrType.I32, [L("n", IrType.I32)], [new IrReturn(I(3))]), .. module.Functions] });
    Assert.That(Names(words), Is.SupersetOf(new[] { "mix$word", "mix$word$" }));
    Assert.That(Called(words, "mix$word", 7), Is.EqualTo("3"));
  }

  /// <summary>Test design 7: a copy has every parameter, also one others can leave out.</summary>
  [Test]
  public void AParameterThatCanBeLeftOut_IsGivenToTheCopy() {
    var (v, c, z) = (L("v", IrType.BigInt), L("c", IrType.I32), L("z", IrType.BigInt));
    var left = Function("left", IrType.BigInt, [v, c], [new IrDeclare(z, Bin(IrBinaryOp.Multiply, R(v), new IrConvert(IrType.BigInt, R(c)))), new IrReturn(Bin(IrBinaryOp.And, R(z), new IrBigConst(ulong.MaxValue)))]) with { Defaults = [I(3)] };
    foreach (var isPublic in new[] { true, false }) {
      var words = Same(new IrModule("Words", [left with { IsPublic = isPublic }, Function("f", IrType.BigInt, [L("n", IrType.I32)], [new IrReturn(Bin(IrBinaryOp.Add, new IrCall("left", IrType.BigInt, [new IrBigConst(5), I(9)]), new IrBigConst(0)))])]));
      Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "left$word", "left$word.v" }));
      Assert.That(words.Functions.Single(function => function.Name == "left$word"), Has.Property("Defaults").Empty.And.Property("IsPublic").False);
      Assert.That(words.Functions.Single(function => function.Name == "left").Defaults, Has.Count.EqualTo(1));
    }
  }

  /// <summary>Test design 11: a second run adds no copy of a copy.</summary>
  [Test]
  public void ASecondRun_AddsNothing() {
    var once = Same(Script(Exported + "export function f(n) { return (mix(BigInt(n)) + high(BigInt(n) << 70n)).toString(); }"));
    var twice = Same(once);
    Assert.That(Names(twice), Is.EqualTo(Names(once)));
    Assert.That(Of(twice, IrType.U64), Is.SupersetOf(Of(once, IrType.U64)));
  }

  /// <summary>Test design 12: where only the search without the copies stays within its budget, there are none; within neither, nothing changes.</summary>
  [Test]
  public void ASearchThatIsTooLong_RunsWithoutCopies() {
    var module = Script(Exported + """
      /** @param {bigint} v @returns {bigint} */
      function own(v) { let word = v & M; word = word ^ (word >> 9n); return word; }
      export function f(n) { return (own(BigInt(n)) ^ mix(BigInt(n) & M)).toString(); }
      """);
    // Between the two limits are 18 visits, wherever they are; a step has to be shorter.
    var found = Enumerable.Range(1, 200).Select(step => JvmWords.Run(module, step * 10)).ToList();
    var kinds = found.Select(words => ReferenceEquals(words, module) ? 0 : Names(words).Contains("mix$word") ? 2 : 1).ToArray();
    Assert.That(kinds, Is.Ordered, string.Join("", kinds));
    Assert.That(kinds.Distinct(), Is.EqualTo(new[] { 0, 1, 2 }), string.Join("", kinds));
    var without = found[Array.IndexOf(kinds, 1)];
    Assert.That(IrVerifier.Verify(without), Is.Empty);
    Assert.That(Of(without, IrType.U64), Does.Contain("own.v"));
    Assert.That(Called(without, "f", 7.0), Is.EqualTo(Called(module, "f", 7.0)));
  }

  /// <summary>Test design 13: random programs whose helpers are exported.</summary>
  [TestCase(1000, 1004)]
  [TestCase(1004, 1070, Category = "Slow")]
  [TestCase(1070, 1135, Category = "Slow")]
  [TestCase(1135, 1200, Category = "Slow")]
  public void DrawnProgramsOfExportedHelpers_KeepTheirValues(int first, int end) {
    var (copies, imported) = (0, 0);
    for (var round = first; round < end; ++round)
      if (JavaScriptFrontend.Import("Words.mjs", DrawnModule(round).Replace("\nfunction ", "\nexport function ", StringComparison.Ordinal)).Module is { } module) {
        ++imported;
        copies += Names(Same(module with { Name = "Words" })).Count(name => name.EndsWith("$word", StringComparison.Ordinal));
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(copies, Is.GreaterThan((end - first) / 2), "the programs have too few copies");
  }

}
