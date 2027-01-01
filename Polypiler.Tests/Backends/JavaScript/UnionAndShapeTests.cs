using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.JavaScript;

/// <summary>
/// The closed tagged unions in JavaScript (#1598): a member's own value where <c>typeof</c> tells the
/// members apart, the pair <c>[tag, payload]</c> otherwise; run on node against the interpreter at
/// ES5 and at ES2022.
/// </summary>
[TestFixture]
public sealed class UnionAndShapeTests {

  private static string Emit(IrModule module, JavaScriptProfile profile) => JavaScriptEmitter.Emit(module, profile).Single().Content;

  [Test]
  public void MembersTypeofTellsApart_AreTheirOwnValues() {
    var text = Emit(UnionCases.Module(), JavaScriptProfile.Default);

    Assert.That(text, Does.Contain("return \"a\";").And.Contain("$unionTag(Make(which), [\"number\", \"string\"])").And.Contain("$union(Make(which), [\"number\", \"string\"], 1)"));
    Assert.That(text, Does.Contain("function $unionTag(value, kinds)").And.Contain("function $union(value, kinds, member)"));
    Assert.That(text, Does.Contain("Make(a) === Make(b)").And.Contain("!(Make(a) === Make(b))"));
    Assert.That(text, Does.Not.Contain("[\"boolean\", \"number\", \"number\", \"string\"]"), "two numbers are a pair");
  }

  [Test]
  public void MembersTypeofCannotTellApart_AreAPair() {
    var text = Emit(UnionCases.Module(), JavaScriptProfile.Default);

    Assert.That(text, Does.Contain("return [1, 2.5];").And.Contain("Pick(which)[0]").And.Contain("$variant(Pick(which), 1)"), "two numbers");
    Assert.That(text, Does.Contain("return [0, null];").And.Contain("$unionEq(Maybe(a), Maybe(b))"), "an optional member");
  }

  [Test]
  public void ComparingAUnionWithAStructMember_IsRefused() {
    var (a, b) = (new IrLocal("a", UnionCases.Kinds), new IrLocal("b", UnionCases.Kinds));
    var module = new IrModule("M", [UnionCases.BoxConstructor(), new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(a), new IrLocalRef(b)))]))]) {
      Types = [UnionCases.Point, UnionCases.Box]
    };

    Assert.That(JavaScriptEmitter.Check(module, JavaScriptProfile.Default).Select(problem => problem.Message).Distinct().Single(), Does.Contain($"'== of {UnionCases.Kinds}' cannot be expressed"));
  }

  [Test]
  public void ALongIsABigIntWhereTheProfileHasOne_AndItsHalvesWhereItHasNot() {
    var union = IrType.Union(IrType.I64, IrType.String);
    var u = new IrLocal("u", union);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [u], [], new IrBlock([new IrReturn(new IrUnionTagOf(new IrLocalRef(u)))]))]);

    Assert.That(Emit(module, JavaScriptProfile.Default), Does.Contain("[\"bigint\", \"string\"]").And.Contain("F(u: bigint | string)"));
    Assert.That(Emit(module, JavaScriptProfile.Parse("es5", "cjs")), Does.Contain("[\"object\", \"string\"]"));
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var compared = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(a), new IrLocalRef(b)))]))]);
    Assert.That(JavaScriptEmitter.Check(compared, JavaScriptProfile.Parse("es5", "cjs")), Is.Not.Empty);
    Assert.That(JavaScriptEmitter.Check(compared, JavaScriptProfile.Default), Is.Empty);
  }

  [Test]
  public void APairUnion_IsDescribedAsThePair() {
    var u = new IrLocal("u", UnionCases.Four);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [u], [], new IrBlock([new IrReturn(new IrUnionTagOf(new IrLocalRef(u)))]))]);

    Assert.That(Emit(module, JavaScriptProfile.Default), Does.Contain("F(u: [tag, value])"));
  }

  [TestCase("es5", "cjs", "u.cjs")]
  [TestCase("es2022", "esm", "u.mjs")]
  [Category("EndToEnd")]
  public void TheCases_ComputeWhatTheInterpreterComputes(string level, string format, string file)
    => Run(UnionCases.Module(), UnionCases.Calls(), JavaScriptProfile.Parse(level, format), file);

  [Test]
  public void ABigIntAndANumber_AreTheirOwnValues_ToldApartByTypeof() {
    var text = Emit(BigNumberUnionCases.Module(), JavaScriptProfile.Default);

    Assert.That(JavaScriptEmitter.Check(BigNumberUnionCases.Module(), JavaScriptProfile.Default), Is.Empty);
    Assert.That(text, Does.Contain("\"bigint\"").And.Contain("\"number\""), text);
    Assert.That(JavaScriptEmitter.Check(BigNumberUnionCases.Module(), JavaScriptProfile.Parse("es5", "cjs")), Is.Not.Empty, "a profile without BigInt refuses it");
  }

  [Test, Category("EndToEnd")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes()
    => Run(BigNumberUnionCases.Module(), BigNumberUnionCases.Calls(), JavaScriptProfile.Default, "b.mjs");

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("EndToEnd")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes()
    => Run(FreshUnionCases.Module(), FreshUnionCases.Calls(), JavaScriptProfile.Default, "f.mjs");

  /// <summary>Runs every call of a module's cases on node and compares what it prints with the interpreter's answers.</summary>
  private static void Run(IrModule module, System.Collections.Generic.IReadOnlyList<(string Function, int[] Arguments)> calls, JavaScriptProfile profile, string file) {
    var text = Emit(module, profile);
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
    var work = Directory.CreateTempSubdirectory("polypiler-unions-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, file), text);
      var list = string.Join(", ", calls.Select(call => $"[\"{call.Function}\", [{string.Join(", ", call.Arguments)}]]"));
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const ns = await import("./{{file}}");
        const m = ns.default ?? ns;
        for (const [name, args] of [{{list}}]) {
          try {
            console.log(String(m[name](...args)));
          } catch (e) {
            console.log(e.constructor.name === "InvalidCastError" ? "trap" : "error: " + e);
          }
        }
        """);
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
      Assert.That(lines, Is.EqualTo(calls.Select(call => UnionCases.Expected(module, call.Function, call.Arguments))), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [Test]
  public void AShape_IsAPlainObjectOfEveryKey_MadeByItsFactory() {
    var text = Emit(ShapeCases.Module(), JavaScriptProfile.Default);
    Assert.That(text, Does.Contain("function FPShape() {").And.Contain("return { x: 0, y: 0 };").And.Contain("= FPShape();").And.Not.Contain("class FPShape"), text);
  }

  [TestCase("es5", "cjs", "s.cjs")]
  [TestCase("es2022", "esm", "s.mjs")]
  [Category("EndToEnd")]
  public void TheShapes_ComputeWhatTheInterpreterComputes(string level, string format, string file) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = Emit(ShapeCases.Module(), profile);
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
    var work = Directory.CreateTempSubdirectory("polypiler-shapes-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, file), text);
      var list = string.Join(", ", ShapeCases.Calls().Select(call => $"[\"{call.Function}\", {UnionCases.Show(call.Argument)}]"));
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const ns = await import("./{{file}}");
        const m = ns.default ?? ns;
        for (const [name, argument] of [{{list}}]) console.log(String(m[name](argument)));
        """);
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(ShapeCases.Calls().Select(ShapeCases.Expected)), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
