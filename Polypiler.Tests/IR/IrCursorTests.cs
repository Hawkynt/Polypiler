using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.IR;

/// <summary>
/// The cursor of a sequence (#1870): opened, stepped by <c>Next</c>, <c>NextOr</c>, <c>MoveNext</c> and
/// <c>Current</c>, walked further by a loop over <c>Rest</c> that leaves it open when the loop breaks,
/// passed to a function - alike in the interpreter, in C# and in JavaScript; every other backend refuses it.
/// </summary>
[TestFixture]
public sealed class IrCursorTests {

  private static readonly IrType Ints = IrType.Array(IrType.I32);

  private static readonly IrType IntCursor = IrType.Cursor(IrType.I32);

  private static IrExpr I(long value) => new IrConst(IrType.I32, value);

  private static IrExpr Add(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Add, left, right);

  private static IrExpr Times(IrExpr left, long factor) => new IrBinary(IrBinaryOp.Multiply, left, I(factor));

  private static IrExpr Open(IrLocal array) => IrCursors.Of(IrCursorOp.Open, new IrArraySequence(new IrLocalRef(array)));

  /// <summary>
  /// <c>Head</c>: the first value by <c>Next</c>, then the sum of the rest. <c>Ended</c>: <c>Next</c> twice,
  /// 7 where the second finds the end. <c>Fallback</c>: <c>NextOr</c> three times. <c>BreakLeaves</c>: a
  /// loop over the rest that breaks at 2, then <c>Next</c>. <c>FromGenerator</c>: a cursor of an iterator.
  /// <c>Twice</c>: a cursor passed to a function. <c>Manual</c>: <c>MoveNext</c> and <c>Current</c>.
  /// <c>Second</c>: a cursor of strings.
  /// </summary>
  private static IrModule Module() {
    var xs = new IrLocal("xs", Ints);
    var c = new IrLocal("c", IntCursor);
    var x = new IrLocal("x", IrType.I32);
    var sum = new IrLocal("sum", IrType.I32);
    var head = new IrLocal("head", IrType.I32);
    var next = IrCursors.Of(IrCursorOp.Next, new IrLocalRef(c));
    IrExpr Or() => IrCursors.Of(IrCursorOp.NextOr, new IrLocalRef(c), I(-1));
    IrStmt OpenC() => new IrAssign(c, Open(xs));

    var headFunction = new IrFunction("Head", true, IrType.I32, [xs], [c, x, sum, head], new IrBlock([
      OpenC(),
      new IrAssign(head, next),
      new IrAssign(sum, I(0)),
      new IrForEachSequence(x, IrCursors.Of(IrCursorOp.Rest, new IrLocalRef(c)), new IrBlock([new IrAssign(sum, Add(new IrLocalRef(sum), new IrLocalRef(x)))])),
      new IrReturn(Add(Times(new IrLocalRef(head), 100), new IrLocalRef(sum)))]));

    var caught = new IrLocal("e", IrType.Object(IrExceptionClass.InvalidOperationException));
    var message = new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [new IrFieldLoad(new IrLocalRef(caught), IrExceptionClass.Message), new IrStrConst(IrCursors.NoMoreElements)]);
    var ended = new IrFunction("Ended", true, IrType.I32, [xs], [c, caught], new IrBlock([
      OpenC(),
      new IrTry(new IrBlock([new IrExprStmt(next), new IrExprStmt(next), new IrReturn(I(0))]),
        [new IrCatch(IrExceptionClass.InvalidOperationException, caught, null, new IrBlock([new IrReturn(new IrConditional(message, I(7), I(8)))]))], null)]));

    var a = new IrLocal("a", IrType.I32);
    var b = new IrLocal("b", IrType.I32);
    var fallback = new IrFunction("Fallback", true, IrType.I32, [xs], [c, a, b], new IrBlock([
      OpenC(),
      new IrAssign(a, Or()),
      new IrAssign(b, Or()),
      new IrReturn(Add(Add(Times(new IrLocalRef(a), 100), Times(new IrLocalRef(b), 10)), Or()))]));

    var breakLeaves = new IrFunction("BreakLeaves", true, IrType.I32, [xs], [c, x], new IrBlock([
      OpenC(),
      new IrForEachSequence(x, IrCursors.Of(IrCursorOp.Rest, new IrLocalRef(c)), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(x), I(2)), new IrBlock([new IrBreak()]), null)])),
      new IrReturn(next)]));

    var n = new IrLocal("n", IrType.I32);
    var i = new IrLocal("i", IrType.I32);
    var generator = new IrFunction("Count", false, IrType.Sequence(IrType.I32, false), [n], [i], new IrBlock([
      new IrAssign(i, I(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrLocalRef(n)), new IrBlock([
        new IrYield(new IrLocalRef(i)),
        new IrAssign(i, Add(new IrLocalRef(i), I(1)))]))]));
    var fromGenerator = new IrFunction("FromGenerator", true, IrType.I32, [n], [c, a, b, x, sum], new IrBlock([
      new IrAssign(c, IrCursors.Of(IrCursorOp.Open, new IrCall("Count", IrType.Sequence(IrType.I32, false), [new IrLocalRef(n)]))),
      new IrAssign(a, next),
      new IrAssign(b, next),
      new IrAssign(sum, I(0)),
      new IrForEachSequence(x, IrCursors.Of(IrCursorOp.Rest, new IrLocalRef(c)), new IrBlock([new IrAssign(sum, Add(new IrLocalRef(sum), new IrLocalRef(x)))])),
      new IrReturn(Add(Add(Times(new IrLocalRef(a), 100), Times(new IrLocalRef(b), 10)), new IrLocalRef(sum)))]));

    var given = new IrLocal("given", IntCursor);
    var take = new IrFunction("Take", false, IrType.I32, [given], [], new IrBlock([new IrReturn(IrCursors.Of(IrCursorOp.Next, new IrLocalRef(given)))]));
    var twice = new IrFunction("Twice", true, IrType.I32, [xs], [c], new IrBlock([
      OpenC(),
      new IrReturn(Add(Times(new IrCall("Take", IrType.I32, [new IrLocalRef(c)]), 10), new IrCall("Take", IrType.I32, [new IrLocalRef(c)])))]));

    var manual = new IrFunction("Manual", true, IrType.I32, [xs], [c, n], new IrBlock([
      OpenC(),
      new IrAssign(n, I(0)),
      new IrWhile(IrCursors.Of(IrCursorOp.MoveNext, new IrLocalRef(c)), new IrBlock([
        new IrAssign(n, Add(Times(new IrLocalRef(n), 10), IrCursors.Of(IrCursorOp.Current, new IrLocalRef(c))))])),
      new IrReturn(new IrLocalRef(n))]));

    var words = new IrLocal("words", IrType.Array(IrType.String));
    var w = new IrLocal("w", IrType.Cursor(IrType.String));
    var second = new IrFunction("Second", true, IrType.String, [words], [w], new IrBlock([
      new IrAssign(w, IrCursors.Of(IrCursorOp.Open, new IrArraySequence(new IrLocalRef(words)))),
      new IrExprStmt(IrCursors.Of(IrCursorOp.Next, new IrLocalRef(w))),
      new IrReturn(IrCursors.Of(IrCursorOp.NextOr, new IrLocalRef(w), new IrStrConst("none")))]));

    // Every local is declared where its function starts, but those a loop or a catch declares.
    IrFunction Declared(IrFunction function)
      => function with { Body = new IrBlock([.. function.Locals.Where(local => local != x && local != caught).Select(local => (IrStmt)new IrDeclare(local, null)), .. function.Body.Statements]) };

    return new IrModule("Cursors", [.. new[] { headFunction, ended, fallback, breakLeaves, generator, fromGenerator, take, twice, manual, second }.Select(Declared)]);
  }

  /// <summary>The calls and what each gives, in one line per call.</summary>
  private static readonly (string Function, object Argument, string Expected)[] Calls = [
    ("Head", new[] { 3, 1, 2 }, "303"),
    ("Head", new[] { 9 }, "900"),
    ("Ended", new[] { 1 }, "7"),
    ("Ended", new[] { 1, 2 }, "0"),
    ("Ended", Array.Empty<int>(), "7"),
    ("Fallback", new[] { 5 }, "489"),
    ("Fallback", new[] { 1, 2, 3 }, "123"),
    ("Fallback", Array.Empty<int>(), "-111"),
    ("BreakLeaves", new[] { 1, 2, 3 }, "3"),
    ("FromGenerator", 4, "15"),
    ("Twice", new[] { 4, 5 }, "45"),
    ("Manual", new[] { 1, 2, 3 }, "123"),
    ("Manual", Array.Empty<int>(), "0"),
    ("Second", new[] { "a", "b" }, "b"),
    ("Second", new[] { "a" }, "none")
  ];

  private static string[] Expected => [.. Calls.Select(call => call.Expected)];

  [Test]
  public void TheModule_IsOneTheVerifierAccepts_AndItsFormatKeeps() {
    var module = Module();
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrGraph.Difference(IrModuleFormat.Read(IrModuleFormat.Write(module)), module), Is.Null);
  }

  [Test]
  public void TheInterpreter_StepsTheCursor()
    => Assert.That(Calls.Select(call => $"{IrInterpreter.Call(Module(), call.Function, [call.Argument])}"), Is.EqualTo(Expected));

  [Test, Category("Slow")]
  public void TheEmittedCSharp_StepsTheCursor() {
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(Module(), CSharpProfile.Default).Single().Content, false);
    Assert.That(Calls.Select(call => $"{build.Method(call.Function).Invoke(null, [call.Argument])}"), Is.EqualTo(Expected));
  }

  [TestCase("es5", "cjs")]
  [TestCase("es2015", "cjs")]
  [TestCase("es2022", "esm")]
  [Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_StepsTheCursor(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = JavaScriptEmitter.Emit(Module(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-cursor-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "cursors" + profile.Extension), text);
      var calls = string.Join("\n", Calls.Select(call => $"console.log(String(m.{call.Function}({Literal(call.Argument)})));"));
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const ns = await import(\"./cursors{profile.Extension}\");\nconst m = ns.default ?? ns;\n{calls}\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(Expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Literal(object argument) => argument switch {
    int[] numbers => $"[{string.Join(", ", numbers)}]",
    string[] texts => $"[{string.Join(", ", texts.Select(text => $"\"{text}\""))}]",
    _ => $"{argument}"
  };

  /// <summary>One case per rule of the types: each operation with operands that do not fit, and with the arity it does not take.</summary>
  [TestCase(IrCursorOp.Open, "'Open' takes a sequence")]
  [TestCase(IrCursorOp.Next, "'Next' takes a cursor")]
  [TestCase(IrCursorOp.NextOr, "'NextOr' takes a cursor and a fallback")]
  [TestCase(IrCursorOp.MoveNext, "'MoveNext' takes a cursor")]
  public void OperandsThatDoNotFit_AreRefused(IrCursorOp op, string problem)
    => Assert.That(() => IrCursors.Of(op, I(1)), Throws.ArgumentException.With.Message.Contains(problem));

  [Test]
  public void AFallbackOfAnotherType_IsRefused() {
    var cursor = new IrLocal("c", IntCursor);
    Assert.That(() => IrCursors.Of(IrCursorOp.NextOr, new IrLocalRef(cursor), new IrStrConst("x")), Throws.ArgumentException.With.Message.Contains("'NextOr' takes a fallback of i32, not str"));
    Assert.That(IrCursors.Signature(IrCursorOp.Current, [IntCursor]), Is.EqualTo(((IrType?)IrType.I32, (string?)null)));
    Assert.That(IrCursors.Signature(IrCursorOp.Rest, [IntCursor]).Type, Is.EqualTo(IrType.Sequence(IrType.I32, false)));
    Assert.That(IntCursor.ToString(), Is.EqualTo("cursor<i32>"));
    Assert.That(IntCursor.IsStorable, Is.True);
    Assert.That(IrType.Cursor(IrType.Void).IsStorable, Is.False);
  }

  [Test]
  public void ANodeOfTheWrongType_IsAFinding() {
    var xs = new IrLocal("xs", Ints);
    var wrong = new IrCursor(IrCursorOp.Next, IrType.Bool, [Open(xs)]);
    var unfit = new IrCursor(IrCursorOp.Next, IrType.I32, [new IrArraySequence(new IrLocalRef(xs))]);
    var module = new IrModule("Wrong", [new IrFunction("F", true, IrType.Void, [xs], [], new IrBlock([new IrExprStmt(wrong), new IrExprStmt(unfit)]))]);
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Has.Some.Contains("Next has the type bool, expected i32").And.Some.Contains("'Next' takes a cursor"));
  }

  [Test]
  public void AModuleWithoutCursors_HasNoRefusal()
    => Assert.That(IrCursors.Refusals(new IrModule("None", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([]))]), "Go"), Is.Empty);

  private static IEnumerable<TestCaseData> Others() {
    yield return new TestCaseData("python", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PythonEmitter.Check(module, PythonProfile.Default)));
    yield return new TestCaseData("rust", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default)));
    yield return new TestCaseData("go", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => GoEmitter.Check(module, GoProfile.Default)));
    yield return new TestCaseData("kotlin", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => KotlinEmitter.Check(module, KotlinProfile.Default)));
    yield return new TestCaseData("cpp", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => CppEmitter.Check(module, CppProfile.Default)));
    yield return new TestCaseData("jvm", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module, JvmProfile.Default)));
    yield return new TestCaseData("msil", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module, MsilProfile.Default)));
    yield return new TestCaseData("perl", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PerlEmitter.Check(module, PerlProfile.Default)));
    yield return new TestCaseData("vbscript", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VBScriptEmitter.Check(module)));
    yield return new TestCaseData("visualbasic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default)));
    yield return new TestCaseData("powerbasic", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default)));
    yield return new TestCaseData("vbnet", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest)));
    yield return new TestCaseData("batch", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => BatchEmitter.Check(module)));
    yield return new TestCaseData("dos622", (Func<IrModule, IReadOnlyList<Diagnostic>>)(module => DosBatchEmitter.Check(module)));
  }

  [TestCaseSource(nameof(Others))]
  public void ABackendWithoutCursors_RefusesThem(string backend, Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(check(Module()).Select(problem => problem.Message), Has.Some.Contains("a stateful iterator cannot be expressed"), backend);

  private static IEnumerable<TestCaseData> Emitters() {
    yield return new TestCaseData("python", (Action<IrModule>)(module => PythonEmitter.Emit(module)));
    yield return new TestCaseData("rust", (Action<IrModule>)(module => RustEmitter.Emit(module, RustProfile.Default)));
    yield return new TestCaseData("go", (Action<IrModule>)(module => GoEmitter.Emit(module)));
    yield return new TestCaseData("kotlin", (Action<IrModule>)(module => KotlinEmitter.Emit(module)));
    yield return new TestCaseData("cpp", (Action<IrModule>)(module => CppEmitter.Emit(module)));
    yield return new TestCaseData("jvm", (Action<IrModule>)(module => JvmEmitter.Emit(module)));
    yield return new TestCaseData("msil", (Action<IrModule>)(module => MsilEmitter.Emit(module)));
    yield return new TestCaseData("perl", (Action<IrModule>)(module => PerlEmitter.Emit(module)));
    yield return new TestCaseData("vbscript", (Action<IrModule>)(module => VBScriptEmitter.Emit(module)));
    yield return new TestCaseData("visualbasic", (Action<IrModule>)(module => VisualBasicEmitter.Emit(module)));
    yield return new TestCaseData("vbnet", (Action<IrModule>)(module => VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)));
  }

  [TestCaseSource(nameof(Emitters))]
  public void ABackendWithoutCursors_DoesNotEmitThem(string backend, Action<IrModule> emit)
    => Assert.That(() => emit(Module()), Throws.ArgumentException.With.Message.Contains("a stateful iterator cannot be expressed"), backend);

}
