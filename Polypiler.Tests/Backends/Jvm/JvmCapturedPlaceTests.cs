using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Closures over a variable that a loop or a catch clause begins (#4405): every pass and every entry has a variable of its own.
/// The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JvmCapturedPlaceTests {

  private const string Source = """
    /** @param {number} n @returns {number} */
    export function numbers(n) { const l = [n, 2]; l.push(3); const fs = []; for (const v of l) fs.push(() => v); return fs[0]() * 100 + fs[1]() * 10 + fs[2](); }
    /** @param {number} n @returns {number} */
    export function words(n) { const l = ['a' + n, 'bcd']; l.push('ef'); const fs = []; for (const v of l) fs.push(() => v.length); return fs[0]() * 100 + fs[1]() * 10 + fs[2](); }
    /** @param {number} n @returns {number} */
    export function counted(n) { const l = [n, 2]; l.push(3); const fs = []; for (let v of l) { v += 1; fs.push(() => v++); } return fs[0]() * 100 + fs[0]() * 10 + fs[1](); }
    /** @param {number} n @returns {number} */
    export function map(n) { const m = new Map([[1, n], [2, 5]]); const fs = []; for (const [k, v] of m) fs.push(() => k * v); return fs[0]() * 100 + fs[1](); }
    /** @param {number} n @returns {number} */
    export function set(n) { const s = new Set([n, 5]); const fs = []; for (const v of s) fs.push(() => v); return fs[0]() * 100 + fs[1](); }
    /** @param {number} n @returns {number} */
    export function caught(n) { const fs = []; for (let i = 0; i < 2; ++i) { try { throw new Error(i === 0 ? 'abc' : 'x'); } catch (e) { fs.push(() => e.message.length + n); } } return fs[0]() * 10 + fs[1](); }
    """;

  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void Closure_KeepsTheVariableOfItsPass(string profile) {
    var imported = JavaScriptFrontend.Import("M.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);

    Assert.That(Run(imported.Module!, profile, "(long) M.numbers(4)", "(long) M.words(4)", "(long) M.counted(4)", "(long) M.map(4)", "(long) M.set(4)", "(long) M.caught(4)"),
      Is.EqualTo("423 232 563 410 405 75"));
  }

  /// <summary>A catch clause behind a filter begins its variable before the filter reads it.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void Filter_ReadsTheCapturedVariableOfItsClause(string profile) {
    var exception = IrType.Object(IrExceptionClass.Exception);
    var function = IrType.Function(IrType.Bool);
    var (e, f) = (L("e", exception), L("f", function));
    var isNull = IrLambda.Of([], IrType.Bool, [], Block(new IrReturn(new IrIsNull(R(e)))));
    var module = new IrModule("M", [new("F", true, IrType.Bool, [], [e, f], Block(
      new IrTry(
        Block(new IrThrow(new IrNew(exception, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), []))),
        [new IrCatch(IrExceptionClass.Exception, e, new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(R(e))), Block(new IrDeclare(f, isNull), new IrReturn(new IrInvoke(IrType.Bool, R(f), []))))],
        null),
      new IrReturn(B(true))))]);

    Assert.That(Run(module, profile, "M.F()"), Is.EqualTo("false"));
  }

  private static string Run(IrModule imported, string profile, params string[] calls) {
    var parsed = JvmProfile.Parse(profile);
    var module = JvmEmitter.Legalize(imported, () => PrecomputedImplementations.Module, parsed);
    return RunHarness(JvmEmitter.Emit(module, parsed), $$"""
      public class Harness {
        public static void main(String[] args) { System.out.println("" + {{string.Join(" + \" \" + ", calls)}}); }
      }
      """);
  }

}
