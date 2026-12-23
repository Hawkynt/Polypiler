using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.String;

/// <summary>
/// <see cref="IrIntrinsicOp.RegexExec"/> (#1895): the first match of a canonical pattern made when the
/// program runs, as the interpreter computes it, and the pattern .NET is given for it.
/// </summary>
[TestFixture]
public sealed class IrRegexExecTests {

  private static readonly IrType _spans = IrType.Array(IrType.I32);

  private static IrIntrinsic Exec(string subject, string pattern, int start)
    => new(IrIntrinsicOp.RegexExec, _spans, [new IrStrConst(subject), new IrStrConst(pattern), new IrConst(IrType.I32, start)]);

  private static int[] Evaluated(IrExpr body) {
    var function = new IrFunction("F", true, body.Type, [], [], new IrBlock([new IrReturn(body)]));
    var module = new IrModule("M", [function]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return (int[])IrInterpreter.Call(module, "F", [])!;
  }

  [Test]
  public void TheOperation_TakesTwoStringsAndAnInt_AndGivesAnArrayOfInts() {
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, _spans, [IrType.String, IrType.String, IrType.I32]), Is.True);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, IrType.I32, [IrType.String, IrType.String, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, _spans, [IrType.String, IrType.String]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, _spans, [IrType.I32, IrType.String, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, _spans, [IrType.String, IrType.I32, IrType.I32]), Is.False);
    Assert.That(IrOperators.Accepts(IrIntrinsicOp.RegexExec, _spans, [IrType.String, IrType.String, IrType.I64]), Is.False);
  }

  [Test]
  public void TheMatch_GivesStartAndLengthOfItAndOfEachGroup() {
    Assert.That(Evaluated(Exec("xxab", "(a)(c)?b", 0)), Is.EqualTo(new[] { 2, 2, 2, 1, -1, 0 }));
    Assert.That(Evaluated(Exec("abab", "ab", 1)), Is.EqualTo(new[] { 2, 2 }));
  }

  [TestCase("abc", "d", 0)]
  [TestCase("abc", "a", 1)]
  [TestCase("abc", "", -1)]
  [TestCase("abc", "", 4)]
  public void NoMatch_GivesAnEmptyArray(string subject, string pattern, int start)
    => Assert.That(Evaluated(Exec(subject, pattern, start)), Is.Empty);

  [Test]
  public void TheEnd_IsAStart()
    => Assert.That(Evaluated(Exec("abc", "", 3)), Is.EqualTo(new[] { 3, 0 }));

  [Test]
  public void TheStart_LeavesLookbehindAndTheAnchorWhereTheyAre() {
    Assert.That(Evaluated(Exec("ab", "(?<=a)b", 1)), Is.EqualTo(new[] { 1, 1 }));
    Assert.That(Evaluated(Exec("ab", "^b", 1)), Is.Empty);
  }

  /// <summary>A backreference to a group without a match matches the empty string, as in ECMAScript.</summary>
  [Test]
  public void ABackreferenceToAGroupWithoutAMatch_MatchesTheEmptyString() {
    Assert.That(Evaluated(Exec("bc", "(a)?b\\1c", 0)), Is.EqualTo(new[] { 0, 2, -1, 0 }));
    Assert.That(Evaluated(Exec("abac", "(a)b\\1c", 0)), Is.EqualTo(new[] { 0, 4, 0, 1 }));
    Assert.That(Evaluated(Exec("x", "\\1(a)|x", 0)), Is.EqualTo(new[] { 0, 1, -1, 0 }));
  }

  /// <summary>
  /// A group inside a repetition keeps its last capture where a later repetition does not take it, as in
  /// .NET and in Microsoft's VBScript; ECMAScript forgets it, so node refuses such a match.
  /// </summary>
  [TestCase("(?:(a)|b)+", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b)*", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b){2}", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b){1,}", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b){0,2}", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("((a)|b)+", "ab", new[] { 0, 2, 1, 1, 0, 1 })]
  [TestCase("(?:(a)|b)?b", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b){1}b", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(a)|b){0,1}b", "ab", new[] { 0, 2, 0, 1 })]
  [TestCase("(?:(?:(a)|b)c)+", "acbc", new[] { 0, 4, 0, 1 })]
  public void AGroupInsideARepetition_KeepsItsLastCapture(string pattern, string subject, int[] expected)
    => Assert.That(Evaluated(Exec(subject, pattern, 0)), Is.EqualTo(expected));

  [TestCase("(a)\\1", "(a)(?(1)\\1|)")]
  [TestCase("[\\1)(]", "[\\1)(]")]
  [TestCase("a\\", "a\\")]
  [TestCase("a)", "a)")]
  [TestCase("(?:(a))+", "(?:(a))+")]
  [TestCase("(?<=(a))+", "(?<=(a))+")]
  [TestCase("(?:(a)){x", "(?:(a)){x")]
  [TestCase("(?:(a)){x}", "(?:(a)){x}")]
  [TestCase("(?:a)+", "(?:a)+")]
  public void DotNet_IsGivenThePatternWithTheseForms(string pattern, string expected)
    => Assert.That(RegexRuntime.ToDotNet(pattern), Is.EqualTo(expected));

}
