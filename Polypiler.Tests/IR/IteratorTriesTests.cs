using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// #1883: the rewrite of a try whose body yields in an iterator function into IR the verifier takes -
/// every step that does not yield guarded by its own try, the exception kept and selected by the
/// original catch clauses after the body - and the shapes it leaves alone.
/// </summary>
[TestFixture]
public sealed class IteratorTriesTests {

  private static readonly IrType Ints = IrType.Sequence(IrType.I32, false);

  private static IrExpr I(long value) => new IrConst(IrType.I32, value);

  private static IrExpr Ref(IrLocal local) => new IrLocalRef(local);

  private static IrLocal Fresh(List<IrLocal> locals, string name, IrType type) {
    var local = new IrLocal($"{name}{locals.Count}", type);
    locals.Add(local);
    return local;
  }

  private static IrExpr Check(IrExpr value, IrExpr divisor) => new IrCall("Check", IrType.I32, [value, divisor]);

  /// <summary><c>Check(v, d)</c>: <c>v + d</c>, and a <c>DivideByZeroException</c> where d is 0.</summary>
  private static IrFunction Checker() {
    var (v, d) = (new IrLocal("v", IrType.I32), new IrLocal("d", IrType.I32));
    var type = IrExceptionClass.DivideByZeroException;
    return new IrFunction("Check", false, IrType.I32, [v, d], [], new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.Equal, Ref(d), I(0)), new IrBlock([new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 1), [new IrStrConst("zero")]))]), null),
      new IrReturn(new IrBinary(IrBinaryOp.Add, Ref(v), Ref(d)))]));
  }

  /// <summary>
  /// <c>Steps(xs)</c>: for every x, yields <c>Check(100, x)</c>, <c>Check(10, x - 1)</c> and 7, and -1
  /// where a check throws; after a throw in the second yield of a step the rest of the step is left,
  /// as Python leaves a try body.
  /// </summary>
  private static (IrModule Module, IrFunction Iterator) Steps() {
    var xs = new IrLocal("xs", IrType.Array(IrType.I32));
    var x = new IrLocal("x", IrType.I32);
    var caught = new IrLocal("e", IrType.Object(IrExceptionClass.DivideByZeroException));
    var attempt = new IrTry(new IrBlock([
        new IrYield(Check(I(100), Ref(x))),
        new IrYield(Check(I(10), new IrBinary(IrBinaryOp.Subtract, Ref(x), I(1)))),
        new IrYield(I(7))]),
      [new IrCatch(IrExceptionClass.DivideByZeroException, caught, null, new IrBlock([new IrYield(I(-1))]))], null);
    var iterator = new IrFunction("Steps", false, Ints, [xs], [x, caught], new IrBlock([
      new IrForEachSequence(x, new IrArraySequence(Ref(xs)), new IrBlock([attempt]))]));
    return (Summed(iterator, "Steps", xs.Type), iterator);
  }

  /// <summary>The module of an iterator and <c>Fold</c>, which folds what it yields into the i32 <c>n * 31 + v</c>, wrapping.</summary>
  private static IrModule Summed(IrFunction iterator, string name, IrType argument) {
    var given = new IrLocal("given", argument);
    var v = new IrLocal("v", IrType.I32);
    var n = new IrLocal("n", IrType.I32);
    var fold = new IrFunction("Fold", true, IrType.I32, [given], [n, v], new IrBlock([
      new IrDeclare(n, I(0)),
      new IrForEachSequence(v, new IrCall(name, Ints, [Ref(given)]), new IrBlock([
        new IrAssign(n, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, Ref(n), I(31)), Ref(v)))])),
      new IrReturn(Ref(n))]));
    return new IrModule("Tries", [iterator, fold, Checker()]);
  }

  private static IrFunction Lowered(IrFunction function) {
    var locals = function.Locals.ToList();
    var body = IteratorTries.Lower(function.Body, (name, type) => Fresh(locals, name, type));
    return function with { Body = body, Locals = locals };
  }

  [Test]
  public void BeforeTheRewrite_TheVerifierRefusesTheYieldInTheTry()
    => Assert.That(IrVerifier.Verify(Steps().Module).Select(finding => finding.Message), Has.Some.Contains("a yield inside a try that has a catch clause"));

  /// <summary>x = 5: 105, 14, 7; x = 0: -1; x = 1: 101, then Check(10, 0) throws: -1 - folded and wrapped to 32 bits.</summary>
  private const int Folded = -1275766441;

  private static IrModule LoweredSteps() {
    var (module, iterator) = Steps();
    return new IrModule(module.Name, [Lowered(iterator), .. module.Functions.Skip(1)]);
  }

  [Test]
  public void AfterTheRewrite_TheVerifierAccepts_AndTheInterpreterRunsAsTheTryReads() {
    var lowered = LoweredSteps();
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrInterpreter.Call(lowered, "Fold", [new[] { 5, 0, 1 }]), Is.EqualTo(Folded));
  }

  [Test, Category("Slow")]
  public void TheEmittedCSharp_RunsAsTheInterpreter() {
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(LoweredSteps(), CSharpProfile.Default).Single().Content, false);
    Assert.That(build.Method("Fold").Invoke(null, [new[] { 5, 0, 1 }]), Is.EqualTo(Folded));
  }

  /// <summary>Below ES2015 the iterator is a state machine of the emitter; from it, a generator.</summary>
  [TestCase("es5", "cjs")]
  [TestCase("es2015", "cjs")]
  [TestCase("es2022", "esm")]
  [Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsTheInterpreter(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = JavaScriptEmitter.Emit(LoweredSteps(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-tries-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "tries" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const ns = await import(\"./tries{profile.Extension}\");\nconst m = ns.default ?? ns;\nconsole.log(String(m.Fold([5, 0, 1])));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(output.Trim(), Is.EqualTo($"{Folded}"), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>
  /// A try that yields nowhere, a function without a try, a catch clause with a filter and a switch that
  /// yields are left as they are; the verifier then judges them as before.
  /// </summary>
  [Test]
  public void ShapesOutsideTheRewrite_AreLeftAsTheyAre() {
    var caught = new IrLocal("e", IrType.Object(IrExceptionClass.Exception));
    IrTry Attempt(IrStmt inside, IrExpr? filter) => new(new IrBlock([inside]), [new IrCatch(IrExceptionClass.Exception, caught, filter, new IrBlock([new IrYield(I(0))]))], null);
    var quiet = new IrBlock([new IrTry(new IrBlock([new IrExprStmt(I(1))]), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([]))], null), new IrYield(I(2))]);
    var plain = new IrBlock([new IrYield(I(1))]);
    var filtered = new IrBlock([Attempt(new IrYield(I(1)), new IrConst(IrType.Bool, 1))]);
    var switched = new IrBlock([new IrTry(new IrBlock([new IrSwitch(I(1), [new IrSwitchSection([1], false, new IrBlock([new IrYield(I(1))]))])]),
      [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([]))], null)]);
    foreach (var body in new[] { quiet, plain, filtered, switched })
      Assert.That(IteratorTries.Lower(body, (name, type) => new IrLocal(name, type)), Is.SameAs(body));
  }

  /// <summary>
  /// A shape the rewrite leaves alone - a switch, a <c>using</c>-free loop over a collection, a do-while
  /// that repeats, a counted loop whose step can throw, a yield in a finally block - keeps the whole try,
  /// wherever in the body it stands: in an if or its else, a loop, a block, a try with a finally block or a loop over a sequence.
  /// </summary>
  [Test]
  public void AShapeLeftAlone_AnywhereInTheBody_KeepsTheTry() {
    var x = new IrLocal("x", IrType.I32);
    var list = new IrLocal("list", IrType.List(IrType.I32));
    IrBlock Yielding() => new([new IrYield(I(1))]);
    IrExpr True() => new IrConst(IrType.Bool, 1);
    IrStmt[] leftAlone = [
      new IrSwitch(I(1), [new IrSwitchSection([1], false, Yielding())]),
      new IrForEachCollection(Ref(list), EnumerationMode.Checked, x, null, Yielding()),
      new IrDoWhile(Yielding(), True()),
      new IrFor(True(), Yielding(), new IrBlock([new IrAssign(x, new IrBinary(IrBinaryOp.Multiply, Ref(x), I(2)))])),
      new IrTry(Yielding(), [], Yielding())];
    foreach (var shape in leftAlone) {
      var inner = new IrBlock([shape]);
      IrStmt[] places = [
        new IrIf(True(), inner, null),
        new IrIf(True(), Yielding(), inner),
        new IrWhile(True(), inner),
        new IrFor(True(), inner, new IrBlock([new IrAssign(x, new IrBinary(IrBinaryOp.Add, Ref(x), I(1)))])),
        new IrDoWhile(inner, new IrConst(IrType.Bool, 0)),
        inner,
        new IrTry(inner, [], new IrBlock([])),
        new IrForEachSequence(x, new IrArraySequence(new IrNewArray(IrType.Array(IrType.I32), I(0))), inner),
        new IrYieldFrom(new IrArraySequence(new IrNewArray(IrType.Array(IrType.I32), I(0))))];
      foreach (var place in places.Take(places.Length - 1)) {
        var body = new IrBlock([new IrTry(new IrBlock([place]), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([]))], null)]);
        Assert.That(IteratorTries.Lower(body, (name, type) => new IrLocal(name, type)), Is.SameAs(body), $"{shape.GetType().Name} in {place.GetType().Name}");
      }
    }
  }

  /// <summary>
  /// In the body's runs, a break and a continue that leave the try go past the wrapper by the flag; one
  /// in a loop of the run stays, a break in a switch leaves the switch and a continue in it the try.
  /// </summary>
  [Test]
  public void JumpsOutOfTheTry_AreCarriedByTheFlag() {
    var x = new IrLocal("x", IrType.I32);
    var n = new IrLocal("n", IrType.I32);
    var xs = new IrLocal("xs", IrType.Array(IrType.I32));
    IrExpr Holds(long value) => new IrBinary(IrBinaryOp.Equal, Ref(x), I(value));
    // for x in xs: try { switch x { 1: continue; 2: break(switch) }; if x == 3 break; while (true) break; yield x } catch { }
    var body = new IrBlock([
      new IrSwitch(Ref(x), [new IrSwitchSection([1], false, new IrBlock([new IrContinue()])), new IrSwitchSection([2], false, new IrBlock([new IrBreak()]))]),
      new IrIf(Holds(3), new IrBlock([new IrBreak()]), null),
      new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([new IrBreak()])),
      new IrYield(Ref(x))]);
    var iterator = new IrFunction("Jumps", false, Ints, [xs], [x], new IrBlock([
      new IrForEachSequence(x, new IrArraySequence(Ref(xs)), new IrBlock([
        new IrTry(body, [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([new IrYield(I(-1))]))], null)]))]));
    var module = Summed(iterator, "Jumps", xs.Type);
    var lowered = new IrModule(module.Name, [Lowered(iterator), .. module.Functions.Skip(1)]);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    // 1 is skipped, 2 and 4 are yielded, 3 ends the loop: (2 * 31) + 4 would follow 3 but the loop stops at it.
    Assert.That(IrInterpreter.Call(lowered, "Fold", [new[] { 1, 2, 3, 4 }]), Is.EqualTo(2));
    Assert.That(IrInterpreter.Call(lowered, "Fold", [new[] { 2, 4 }]), Is.EqualTo((2 * 31) + 4));
  }

}
