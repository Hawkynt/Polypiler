using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Intrinsics;

/// <summary>
/// The steps of <c>tests/features/intrinsics/int-limbs8.feature</c> (#2233): an operation of the IR on
/// two operands, legalized at the limb width 8 into the helper of the runtime library and run in the
/// interpreter; and the fixture CRC-32 translated with the test profile <c>narrow8</c>, whose legalized
/// module computes on bytes alone and whose generated class, compiled, computes what the fixture does.
/// </summary>
[Binding, Scope(Feature = "Integer arithmetic over 8-bit limbs")]
public sealed class Limbs8Steps(PrototypeScenario scenario) {

  private IrType _type = IrType.U32;
  private long[] _values = [];
  private object? _result;
  private IrException? _trap;
  private string _generated = "";

  [Given(@"^the (u32|i32) values (\S+) and (\S+)$")]
  public void Values(string type, string a, string b) {
    this._type = type == "u32" ? IrType.U32 : IrType.I32;
    this._values = [Number(a), Number(b)];
  }

  [When(@"^the Limbs8 helper for (add|mul|div|sdiv) runs$")]
  public void Runs(string op) {
    var binary = op switch {
      "add" => IrBinaryOp.Add,
      "mul" => IrBinaryOp.Multiply,
      _ => IrBinaryOp.Divide
    };
    var (a, b) = (new IrLocal("a", this._type), new IrLocal("b", this._type));
    var node = new IrBinary(binary, new IrLocalRef(a), new IrLocalRef(b));
    var module = new IrModule("M", [new IrFunction("F", true, this._type, [a, b], [], new IrBlock([new IrReturn(node)]))]);
    var legalized = LibraryLegalization.Lower(module, () => PrecomputedImplementations.Module, NarrowIntegerLibrary.Rewrite(8));
    Assert.That(legalized.Functions.Select(function => function.Name), Has.Some.Contains("Limbs32"), "the operation is the call of a helper of the limbs");
    try {
      this._result = IrInterpreter.Call(legalized, "F", [.. this._values.Select(this.Host)]);
    } catch (IrException exception) {
      this._trap = exception;
    }
  }

  [Then(@"^it returns (\S+)$")]
  public void Returns(string expected) {
    Assert.That(this._trap, Is.Null, this._trap?.Message);
    Assert.That(this._result, Is.EqualTo(this.Host(Number(expected))));
  }

  [Then(@"^it raises the IR's (overflow|division-by-zero) trap$")]
  public void Raises(string trap) {
    Assert.That(this._trap, Is.Not.Null, $"no trap, but {this._result}");
    Assert.That(this._trap!.Class, Is.EqualTo(IrExceptionClass.Of(trap == "overflow" ? IrTrap.IntegerOverflow : IrTrap.DivideByZero)));
  }

  [Given("^the prototype fixture of CRC-32$")]
  public void Crc32() {
    scenario.Workspace.Copy(PrototypeFixture.PathOf("Crc32"), "Crc32.cs");
    scenario.Source = "Crc32.cs";
    scenario.Fixture = "Crc32";
  }

  [When("^it is translated to C# with the test profile narrow8$")]
  public void Translated() => this._generated = scenario.Translate(scenario.Source, "csharp", "csharp", "--profile", "narrow8").Text;

  /// <summary>
  /// The module the C# backend legalizes for narrow8 has no operation beyond a byte (the check of
  /// <see cref="NarrowIntegerLibrary.Wider"/>), and the class it generated calls the limb helpers for
  /// every operation on <c>uint</c> and <c>int</c>.
  /// </summary>
  [Then("^the generated code uses only byte arithmetic$")]
  public void OnlyBytes() {
    var module = PrototypeFixture.Imported("Crc32");
    var legalized = CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Narrow8, FloatMode.Strict);
    Assert.That(NarrowIntegerLibrary.Wider(legalized), Is.Empty);
    Assert.That(this._generated, Does.Contain("// Profile: narrow8, C# 14.").And.Contain("XorLimbs32(").And.Contain("ShiftRightLimbs32("));
  }

  /// <summary>The generated class, compiled with overflow checking off and on, computes every vector of the fixture as the fixture compiled itself does.</summary>
  [Then("^it computes the fixture's vectors$")]
  public void Vectors() {
    foreach (var checking in new[] { false, true }) {
      var build = GeneratedCSharp.Compile(this._generated, checking);
      foreach (var call in PrototypeCases.For("Crc32"))
        Assert.That(PrototypeFixture.InvokedOutcome(build.Method(call.Method), call), Is.EqualTo(PrototypeFixture.CompiledOutcome("Crc32", call)), $"{call.Method}, CheckOverflow {checking}");
    }
  }

  private object Host(long value) => this._type == IrType.U32 ? (uint)value : (int)value;

  private static long Number(string text)
    => text.StartsWith("0x", StringComparison.Ordinal) ? long.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : long.Parse(text, CultureInfo.InvariantCulture);

}
