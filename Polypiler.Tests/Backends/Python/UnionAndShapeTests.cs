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
  public void TheCases_ComputeWhatTheInterpreterComputes() {
    var module = UnionCases.Module();
    var text = Emit(module);
    var names = PythonEmitter.FunctionNames(module);
    var calls = UnionCases.Calls();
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

}
