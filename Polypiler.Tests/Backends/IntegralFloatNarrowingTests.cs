using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Tests.Backends;

/// <summary>
/// O0030 in the legalizations of C#, Rust, Perl and Python (#2673): each narrows the integral floats
/// of a module unless the options switch the pass off, and all four share one optimization number.
/// </summary>
[TestFixture]
public sealed class IntegralFloatNarrowingTests {

  private const string Source = """
    const T = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
    function a(i) { return (i * 13 + 16) % 17; }
    export function f(i) { i = i | 0; return T[a(i + 9)]; }
    export function g(x) { const p = (x | 0) % 17; return 1 / p; }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("idx.mjs", Source).Module!);

  private static IrModule Legalized(string target, TargetPassOptions? passes) => target switch {
    "csharp" => CSharpEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate, null, passes),
    "rust" => RustEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module, RustProfile.Default, null, passes),
    "perl" => PerlEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module, PerlProfile.Default, FloatMode.Accurate, passes),
    _ => PythonEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate, null, passes)
  };

  private static IReadOnlyList<string> Names(IrModule module) => [.. module.Functions.Select(function => function.Name)];

  [TestCase("csharp", IrTypeKind.I32, IrTypeKind.I64), TestCase("rust", IrTypeKind.I32, IrTypeKind.I64), TestCase("perl", IrTypeKind.I32, IrTypeKind.I64)]
  [TestCase("python", IrTypeKind.BigInt, IrTypeKind.BigInt)]
  public void EachBackend_ComputesTheIndexWithTheIntegerCopy(string target, IrTypeKind result, IrTypeKind parameter) {
    var legalized = Legalized(target, null);
    var copy = legalized.Functions.Single(function => function.Name == "a$integral");
    Assert.That(copy.ReturnType.Kind, Is.EqualTo(result));
    Assert.That(copy.Parameters.Single().Type.Kind, Is.EqualTo(parameter));
    // The sign of p's zero is seen by 1 / p: p stays a float.
    var g = legalized.Functions.Single(function => function.Name == "g");
    Assert.That(g.Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.F64));
  }

  [TestCase("csharp"), TestCase("rust"), TestCase("perl"), TestCase("python")]
  public void TheOptions_SwitchTheNarrowingOff(string target) {
    Assert.That(Names(Legalized(target, TargetPassOptions.Default)), Has.Member("a$integral"));
    Assert.That(Names(Legalized(target, TargetPassOptions.None)), Has.No.Member("a$integral"));
    Assert.That(Names(Legalized(target, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Has.No.Member("a$integral"));
    Assert.That(Names(Legalized(target, new TargetPassOptions { Disabled = new HashSet<string> { "O0500" } })), Has.Member("a$integral"));
  }

  [Test]
  public void TheBackends_ShareOneNumber() {
    Assert.That(IntegralFloatNarrowing.Entry, Is.EqualTo(new PassEntry("O0030", "integral float narrowing", PassStage.Target, PassKind.Optional)));
    Assert.That(PythonEmitter.IntegralFloats, Is.SameAs(IntegralFloatNarrowing.Entry));
  }

  [Test]
  public void Run_RefusesNoModule_AndAnIntegerOfNoForm() {
    Assert.That(() => IntegralFloatNarrowing.Run(null!, IrType.I64, null), Throws.ArgumentNullException);
    Assert.That(() => IntegralFloatNarrowing.Run(_module.Value, IrType.I32, null), Throws.ArgumentException);
    Assert.That(IntegralFloatNarrowing.Run(_module.Value, IrType.I32, TargetPassOptions.None), Is.SameAs(_module.Value));
  }

}
