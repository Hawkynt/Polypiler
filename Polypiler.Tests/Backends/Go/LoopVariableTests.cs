using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Go;

/// <summary>The counters of JavaScript's <c>for (let …)</c> that closures capture, in Go (#3729).</summary>
[TestFixture]
public sealed class LoopVariableTests {

  private const string Before = "go1.21";
  private const string Since = "go1.22";

  /// <summary>A loop with a list of closures <c>fs</c>.</summary>
  private static Core.IR.IrModule Loop(string loop) => JavaScriptFrontend.Import("m.mjs", $"export function f(n) {{ const fs = []; {loop} return fs.length > 0 ? fs[0]() : 0; }}").Module!;

  private static string Emitted(string loop, string profile) => string.Join("\n", GoIr.Legalized(Loop(loop), profile).Select(file => file.Content));

  [TestCase("for (let i = 0; i < (n | 0); i++) fs.push(() => i * 2);", Before, "i++ {\n\t\ti := i\n", TestName = "ACounter_IsCopied_BeforeGo122")]
  [TestCase("for (let i = 0, j = 10; i < (n | 0); i++) fs.push(() => i * 100 + j);", Since, "i := i\n", TestName = "ACounterBesideTheClause_IsCopied")]
  [TestCase("for (let i = 0, j = 10; i < (n | 0); i++) fs.push(() => i * 100 + j);", Before, "j := j\n", TestName = "TheCounterOfTheClause_IsCopiedToo_BeforeGo122")]
  [TestCase("for (let i = 0, j = 10; i < (n | 0); i++, j--) fs.push(() => i * 100 + j);", Since, "\t\t\t{\n\t\t\t\ti := i\n\t\t\t\tj := j\n\t\t\t\t*fs = append(*fs, func() float64 {\n\t\t\t\t\treturn float64(i*100.0) + j\n\t\t\t\t})\n\t\t\t}\n\t\t\ti += 1.0\n", TestName = "TwoSteps_StandBehindTheBlockOfTheCopies")]
  [TestCase("for (let i = 0; i < (n | 0); i++) { fs.push(() => i * 100); i++; }", Since, "for i := ", TestName = "AWrittenCounter_IsTheOneOfTheClause_SinceGo122")]
  public void ACapturedCounter(string loop, string profile, string expected) => Assert.That(Emitted(loop, profile), Does.Contain(expected));

  [TestCase("for (let i = 0; i < (n | 0); i++) fs.push(() => i * 2);", Since)]
  [TestCase("for (let i = 0; i < (n | 0); i++) fs.push(() => 2);", Before)]
  [TestCase("for (var i = 0; i < (n | 0); i++) fs.push(() => i * 2);", Before)]
  public void ACounterOfTheClauseOrOfAllPasses_IsNotCopied(string loop, string profile) => Assert.That(Emitted(loop, profile), Does.Not.Contain("i := i\n"));

  [TestCase("for (let i = 0; i < (n | 0); i++) { fs.push(() => i * 100); i++; }", Before, TestName = "WrittenByTheBody")]
  [TestCase("for (let i = 0; i < (n | 0); i++) fs.push(() => { i += 2; return i; });", Before, TestName = "WrittenByAClosure")]
  [TestCase("for (let i = 0, j = 0; i < (n | 0); i++, j++) fs.push(() => { i += 2; return i + j; });", Since, TestName = "WrittenByAClosure_WithoutAClause")]
  [TestCase("for (let i = 0; i < (n | 0); fs.push(() => i), i++) { n--; }", Since, TestName = "CapturedByTheStep")]
  public void ACounterNoCopyStandsFor_IsRefused(string loop, string profile)
    => Assert.That(GoIr.Problems(Loop(loop), profile), Has.Some.Contains("PLY2160").And.Some.Contains("per-iteration loop variable i"));

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreWritten(string profile)
    => Assert.That(GoFixtures.Translate(JavaScriptFrontend.Import("m.mjs", GoLoopVariableCases.Source).Module!, GoProfile.Parse(profile)).Problems, Is.Empty);

}
