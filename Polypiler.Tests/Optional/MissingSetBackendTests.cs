using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.Cpp;
using Polypiler.Cli;
using Polypiler.Prototype.Testing;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// The optional of several missing values (#2029, step 2a) run on the targets against the interpreter:
/// JavaScript writes <c>null</c>, <c>undefined</c> and its own sentinel of <c>Empty</c>; C#, Python and
/// C++ write the struct of the missing value and the value, which compares as a value.
/// </summary>
[TestFixture]
public sealed class MissingSetBackendTests {

  private static readonly IrType Number = IrMissingSetsLoweringTests.Number;

  /// <summary>The pairs <c>Eq</c> compares: equal and unequal missing values, a missing value and a value, equal and unequal values.</summary>
  private static readonly (double Left, double Right)[] Pairs = [(0.5, 0.5), (0.5, 1.5), (1.5, 2.5), (2.5, 2.5), (2.5, 4), (4, 4), (4, 5)];

  /// <summary>
  /// <c>Eq(p, q)</c>: whether the optionals <c>Make</c> makes of <c>p</c> and <c>q</c> are equal, as the
  /// struct says: the same missing value, or equal values. The IR compares no optionals, so the
  /// comparison is added to the lowered module.
  /// </summary>
  private static IrModule Compared() {
    var n = new IrLocal("n", IrType.F64);
    IrExpr Less(double bound) => new IrBinary(IrBinaryOp.Less, new IrLocalRef(n), IrMissingSetsLoweringTests.D(bound));
    var make = new IrFunction("Make", false, Number, [n], [], new IrBlock([new IrReturn(
      new IrConditional(Less(1), new IrNone(Number) { Missing = IrMissing.Null },
        new IrConditional(Less(2), new IrNone(Number) { Missing = IrMissing.Undefined },
          new IrConditional(Less(3), new IrNone(Number) { Missing = IrMissing.Empty }, new IrSome(new IrLocalRef(n), IrMissings.All)))))]));
    var lowered = IrMissingSets.ToStructs(new IrModule("M", [make]));
    var type = IrType.Struct(lowered.Types.OfType<IrStructType>().Single());
    var (p, q) = (new IrLocal("p", IrType.F64), new IrLocal("q", IrType.F64));
    var eq = new IrFunction("Eq", true, IrType.Bool, [p, q], [], new IrBlock([new IrReturn(
      new IrStructEquals(new IrCall("Make", type, [new IrLocalRef(p)]), new IrCall("Make", type, [new IrLocalRef(q)])))]));
    return lowered with { Functions = [.. lowered.Functions, eq] };
  }

  private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>What the interpreter says: one line per call of <c>F</c>, then of <c>Eq</c>.</summary>
  private static string[] Expected() {
    var module = IrMissingSetsLoweringTests.Scenario();
    var compared = Compared();
    Assert.That(IrVerifier.Verify(compared), Is.Empty);
    return [
      .. IrMissingSetsLoweringTests.Arguments.Select(argument => Text((double)IrInterpreter.Call(module, "F", [argument])!)),
      .. Pairs.Select(pair => (bool)IrInterpreter.Call(compared, "Eq", [pair.Left, pair.Right])! ? "true" : "false")
    ];
  }

  [Test]
  public void TheComparison_IsTheValueSemanticsOfTheOptional()
    => Assert.That(Expected().Skip(IrMissingSetsLoweringTests.Arguments.Length), Is.EqualTo(new[] { "true", "false", "false", "true", "false", "true", "false" }));

  [Test, Category("Slow")]
  public void CSharp_ComputesWhatTheInterpreterComputes() {
    static string Emitted(IrModule module)
      => CSharpEmitter.Emit(CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate), CSharpProfile.Default)[0].Content;

    var text = Emitted(IrMissingSetsLoweringTests.Scenario());
    var build = GeneratedCSharp.Compile(text, false);
    var compared = GeneratedCSharp.Compile(Emitted(Compared()), false);
    var actual = IrMissingSetsLoweringTests.Arguments.Select(argument => Text((double)build.Method("F").Invoke(null, [argument])!))
      .Concat(Pairs.Select(pair => (bool)compared.Method("Eq").Invoke(null, [pair.Left, pair.Right])! ? "true" : "false"));
    Assert.That(actual, Is.EqualTo(Expected()), text);
    Assert.That(() => build.Method("U").Invoke(null, [1.0]), Throws.Exception, text);
    var boundary = GeneratedCSharp.Compile(Emitted(IrMissingSetsLoweringTests.Public()), false).Method("P");
    Assert.That(new object?[] { null, 0.0, 3.0 }.Select(argument => boundary.Invoke(null, [argument])), Is.EqualTo(new object?[] { 1.0, null, 6.0 }));
    Assert.That(build.Method("U").Invoke(null, [4.0]), Is.EqualTo(4.0), text);
  }

  [Test, Category("EndToEnd")]
  public void Python_ComputesWhatTheInterpreterComputes() {
    static string Emitted(IrModule module) {
      var legalized = PythonEmitter.Legalize(module, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate);
      return PythonEmitter.Emit(legalized, PythonProfile.Default).Single().Content;
    }

    var scenario = IrMissingSetsLoweringTests.Scenario();
    var compared = Compared();
    var (f, u, eq) = (PythonEmitter.FunctionNames(scenario)["F"], PythonEmitter.FunctionNames(scenario)["U"], PythonEmitter.FunctionNames(compared)["Eq"]);
    var script = Emitted(scenario) + "\n\n" + Emitted(compared).Replace("from __future__ import annotations\n", "", StringComparison.Ordinal) + $$"""


      for argument in [{{string.Join(", ", IrMissingSetsLoweringTests.Arguments.Select(Text))}}]:
          print(repr(float({{f}}(argument))))
      for p, q in [{{string.Join(", ", Pairs.Select(pair => $"({Text(pair.Left)}, {Text(pair.Right)})"))}}]:
          print("true" if {{eq}}(p, q) else "false")
      print(repr(float({{u}}(4.0))))
      try:
          {{u}}(1.0)
          print("no trap")
      except Exception:
          print("trap")
      """;
    var lines = Run("python3", script, ".py");
    Assert.That(lines, Is.EqualTo(Expected().Select(line => line.Contains('.') || line is "true" or "false" ? line : line + ".0").Append("4.0").Append("trap")), script);
  }

  [Test, Category("EndToEnd")]
  public void JavaScript_WritesTheThreeMissingValuesNatively() {
    var scenario = IrMissingSetsLoweringTests.Scenario();
    var text = LegalizedJavaScript.Emit(scenario, JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("const $empty = Object.freeze({});").And.Contain("void 0").And.Not.Contain("Missing_f64"), text);
    var script = text + $$"""

      for (const argument of [{{string.Join(", ", IrMissingSetsLoweringTests.Arguments.Select(Text))}}]) console.log(String(F(argument)));
      console.log(String(U(4)));
      try { U(1); console.log("no trap"); } catch (e) { console.log("trap"); }
      """;
    var lines = Run("node", script, ".js");
    Assert.That(lines, Is.EqualTo(Expected().Take(IrMissingSetsLoweringTests.Arguments.Length).Append("4").Append("trap")), script);
  }

  [Test, Category("EndToEnd")]
  public void Cpp_ComputesWhatTheInterpreterComputes() {
    var expected = Expected();
    var calls = string.Join("\n", IrMissingSetsLoweringTests.Arguments.Select((argument, index) => $"  check(m::f({Text(argument)}) == {expected[index]}, {index});"));
    var driver = $$"""
      #include "m.hpp"
      #include <cstdio>
      #include <cstdlib>
      static void check(bool holds, int index) { if (!holds) { std::printf("call %d\n", index); std::exit(1); } }
      int main() {
      {{calls}}
        check(m::u(4) == 4, 100);
        try { m::u(1); return 2; } catch (...) {}
        return 0;
      }
      """;
    CppTestHarness.CompileAndRun(CppTestHarness.Legalize(IrMissingSetsLoweringTests.Scenario(), CppProfile.Default), CppProfile.Default, driver);
  }

  /// <summary>Rust writes the struct as it writes any equatable struct, and refuses nothing of the scenario.</summary>
  [Test]
  public void Rust_WritesTheStruct() {
    Assert.That(RustCrates.Check(IrMissingSetsLoweringTests.Scenario()).Select(problem => problem.Message), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(IrMissingSetsLoweringTests.Scenario()));
    Assert.That(text, Does.Contain("MissingF64").And.Not.Contain("Option<f64>"), text);
  }

  private static string[] Run(string program, string script, string extension) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-missing-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var path = Path.Combine(directory, "script" + extension);
      File.WriteAllText(path, script);
      var start = new ProcessStartInfo(program, program == "python3" ? ["-I", path] : [path]) { RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + "\n" + script);
      return output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
