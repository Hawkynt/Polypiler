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
/// An <see cref="IrExceptionClass.IoError"/> of a kind the program names (#1851): made with
/// <see cref="IrExceptionClass.IoErrorOfKind"/>, thrown and caught, it carries its message, its kind and
/// no path in the interpreter, in C# and in JavaScript; a backend without the class refuses it.
/// </summary>
[TestFixture]
public sealed class IoErrorOfKindTests {

  private const string Text = "bad é";

  /// <summary>
  /// <c>Kind(k)</c> and <c>Message(k)</c> throw an error of the kind <c>k</c> and give what the catch
  /// reads of it; <c>Pathless(k)</c> whether its path is <c>null</c>.
  /// </summary>
  private static IrModule Module() {
    IrFunction Catching(string name, IrType result, Func<IrExpr, IrExpr> read) {
      var (kind, caught) = (new IrLocal("kind", IrType.I32), new IrLocal("e", IrType.Object(IrExceptionClass.IoError)));
      var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [new IrStrConst(Text), new IrLocalRef(kind)]));
      return new IrFunction(name, true, result, [kind], [caught], new IrBlock([
        new IrTry(new IrBlock([thrown]), [new IrCatch(IrExceptionClass.IoError, caught, null, new IrBlock([new IrReturn(read(new IrLocalRef(caught)))]))], null)]));
    }

    return new IrModule("Errors", [
      Catching("Kind", IrType.I32, error => new IrFieldLoad(error, IrExceptionClass.Kind)),
      Catching("Message", IrType.String, error => new IrFieldLoad(error, IrExceptionClass.Message)),
      Catching("Pathless", IrType.Bool, error => new IrIsNull(new IrFieldLoad(error, IrExceptionClass.Path)))
    ]);
  }

  private static int[] Kinds => [.. Enum.GetValues<IrIoErrorKind>().Select(kind => (int)kind)];

  private static string Expected(int kind) => $"{kind} {Text} True";

  [Test]
  public void TheConstructor_TakesAMessageAndAKind() {
    Assert.That(IrExceptionClass.IsLibrary(IrExceptionClass.IoErrorOfKind), Is.True);
    Assert.That(IrExceptionClass.Parameters(IrExceptionClass.IoErrorOfKind), Is.EqualTo(new[] { IrType.String, IrType.I32 }));
    Assert.That(IrExceptionClass.ConstructorOf(IrExceptionClass.IoErrorOfKind.Function), Is.SameAs(IrExceptionClass.IoErrorOfKind));
    Assert.That(IrExceptionClass.ArgumentException.Constructors, Has.Count.EqualTo(3), "the other library classes have no constructor of a kind");
  }

  [Test]
  public void TheModule_IsOneTheVerifierAccepts_AndItsFormatKeeps() {
    var module = Module();
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrGraph.Difference(IrModuleFormat.Read(IrModuleFormat.Write(module)), module), Is.Null);
  }

  [Test]
  public void ArgumentsOfOtherTypes_AreAFinding() {
    var thrown = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [new IrConst(IrType.I32, 1), new IrStrConst("x")]));
    var module = new IrModule("Wrong", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([thrown]))]);
    Assert.That(IrVerifier.Verify(module), Is.Not.Empty);
  }

  [TestCaseSource(nameof(Kinds))]
  public void TheInterpreter_GivesTheKindTheMessageAndNoPath(int kind)
    => Assert.That($"{IrInterpreter.Call(Module(), "Kind", [kind])} {IrInterpreter.Call(Module(), "Message", [kind])} {IrInterpreter.Call(Module(), "Pathless", [kind])}", Is.EqualTo(Expected(kind)));

  [Test, Category("Slow")]
  public void TheEmittedCSharp_GivesTheKindTheMessageAndNoPath() {
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(Module(), CSharpProfile.Default).Single().Content, false);
    Assert.That(Kinds.Select(kind => $"{build.Method("Kind").Invoke(null, [kind])} {build.Method("Message").Invoke(null, [kind])} {build.Method("Pathless").Invoke(null, [kind])}"), Is.EqualTo(Kinds.Select(Expected)));
  }

  [TestCase("es5", "cjs")]
  [TestCase("es2022", "esm")]
  [Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_GivesTheKindTheMessageAndNoPath(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = JavaScriptEmitter.Emit(Module(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-ioerror-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "errors" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const ns = await import("./errors{{profile.Extension}}");
        const m = ns.default ?? ns;
        for (const kind of [{{string.Join(", ", Kinds)}}]) console.log(`${m.Kind(kind)} ${m.Message(kind)} ${m.Pathless(kind) ? "True" : "False"}`);
        """);
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(Kinds.Select(Expected)), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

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
  public void ABackendWithoutTheClass_RefusesIt(string backend, Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(check(Module()).Select(problem => problem.Message), Has.Some.Contains("IoError of a kind"), backend);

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
  public void ABackendWithoutTheClass_DoesNotEmitIt(string backend, Action<IrModule> emit)
    => Assert.That(() => emit(Module()), Throws.ArgumentException.With.Message.Contains("IoError of a kind"), backend);

}
