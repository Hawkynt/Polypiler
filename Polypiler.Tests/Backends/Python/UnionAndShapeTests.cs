using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// The closed tagged unions in Python (#1599): a member's own value, hinted <c>A | B</c>, where Python's
/// types tell the members apart, the tagged tuple otherwise; run on CPython against the interpreter.
/// </summary>
[TestFixture]
public sealed class UnionAndShapeTests {

  private static string Emit(IrModule module, PythonProfile? profile = null) => PythonEmitter.Emit(module, profile ?? PythonProfile.Default).Single().Content;

  [Test]
  public void MembersTheirTypesTellApart_AreTheirOwnValues_HintedAsTheirUnion() {
    var text = Emit(UnionCases.Module());

    Assert.That(text, Does.Contain("-> int | str:").And.Contain("return \"a\"").And.Contain("_ply_union_tag(_make(which), (int, str))").And.Contain("_ply_union(_make(which), (int, str), 1)"));
    Assert.That(text, Does.Contain("def _ply_union_tag(value: object, kinds: tuple) -> int:"));
    Assert.That(text, Does.Contain("_ply_union_eq(_make(a), _make(b), (int, str))").And.Contain("not _ply_union_eq("));
    Assert.That(text, Does.Contain("-> Box | str:").And.Contain("(object, str)"), "an object is what is none of the other types");
  }

  [Test]
  public void MembersTheirTypesCannotTellApart_AreATaggedTuple() {
    var text = Emit(UnionCases.Module());

    Assert.That(text, Does.Contain("return (3, \"t\")").And.Contain("_kind(which)[0]").And.Contain("_ply_variant(_kind(which), 1)"), "an optional member");
    Assert.That(text, Does.Contain("_ply_union_pair_eq(_maybe(a), _maybe(b), (False, False))"));
    Assert.That(text, Does.Contain("def _kind(which: int) -> tuple:"));
    Assert.That(text, Does.Contain("def _pick(which: int) -> bool | float | int | str:").And.Contain("(bool, float, int, str)"), "a bool is no int to the tag");
  }

  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var (a, b) = (new IrLocal("a", UnionCases.Kinds), new IrLocal("b", UnionCases.Kinds));
    var module = new IrModule("M", [UnionCases.BoxConstructor(), new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]) {
      Types = [UnionCases.Point, UnionCases.Box]
    };

    Assert.That(PythonEmitter.Check(module, PythonProfile.Default).Select(problem => problem.Message), Has.Some.Contains($"'== of {UnionCases.Kinds}' cannot be expressed"));
  }

  [Test, Category("EndToEnd")]
  public void TheCases_ComputeWhatTheInterpreterComputes()
    => Run(UnionCases.Module(), UnionCases.Calls());

  [Test]
  public void ABigIntAndANumber_AreTheirOwnValues_AnIntAndAFloat() {
    var text = Emit(BigNumberUnionCases.Module());

    Assert.That(text, Does.Contain("_ply_union_tag(_make(which), (int, float))").And.Contain("_ply_union(_make(which), (int, float), 0)"));
    Assert.That(text, Does.Contain("-> int | float:"));
    Assert.That(PythonEmitter.Check(BigNumberUnionCases.Module(), PythonProfile.Default), Is.Empty);
  }

  [Test, Category("EndToEnd")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes()
    => Run(BigNumberUnionCases.Module(), BigNumberUnionCases.Calls());

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("EndToEnd")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes()
    => Run(FreshUnionCases.Module(), FreshUnionCases.Calls());

  /// <summary>Runs every call of a module's cases on CPython and compares what it prints with the interpreter's answers.</summary>
  private static void Run(IrModule module, System.Collections.Generic.IReadOnlyList<(string Function, int[] Arguments)> calls) {
    var text = Emit(module);
    var names = PythonEmitter.FunctionNames(module);
    var list = string.Join(", ", calls.Select(call => $"({names[call.Function]}, ({string.Join(", ", call.Arguments)},))"));
    var script = text + $$"""


      for function, arguments in [{{list}}]:
          try:
              result = function(*arguments)
              print("true" if result is True else "false" if result is False else (str(int(result)) if isinstance(result, float) and result.is_integer() else str(result)))
          except InvalidCastError:
              print("trap")
      """;
    var start = new ProcessStartInfo("python3", ["-I", "-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error + "\n" + script);
    var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    Assert.That(lines, Is.EqualTo(calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments))), script);
  }

  [Test]
  public void AShape_IsASlottedDataclass_OrAClassOfSlotsBefore310() {
    var text = Emit(ShapeCases.Module());
    Assert.That(text, Does.Contain("@dataclass(slots=True, eq=False)\nclass FPShape:").And.Contain("    x: int = 0"), text);
    var old = Emit(ShapeCases.Module(), PythonProfile.Parse("3.8"));
    Assert.That(old, Does.Contain("class FPShape:\n    __slots__ = (\"x\", \"y\")").And.Not.Contain("slots=True"), old);
  }

  [TestCase("3.14")]
  [TestCase("3.8")]
  [Category("EndToEnd")]
  public void TheShapes_ComputeWhatTheInterpreterComputes(string version) {
    var module = ShapeCases.Module();
    var text = Emit(module, PythonProfile.Parse(version));
    var names = PythonEmitter.FunctionNames(module);
    var list = string.Join(", ", ShapeCases.Calls().Select(call => $"({names[call.Function]}, {(call.Argument is bool truth ? (truth ? "True" : "False") : UnionCases.Show(call.Argument))})"));
    var script = text + $$"""


      for function, argument in [{{list}}]:
          print(function(argument))
      """;
    var start = new ProcessStartInfo("python3", ["-I", "-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error + "\n" + script);
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(ShapeCases.Calls().Select(ShapeCases.Expected)), script);
  }

}
