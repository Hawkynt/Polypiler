using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A static getter (#2494): <c>Class.key</c> calls it as a static method of no parameters, every time it is read, as JavaScript
/// runs the getter at every read - the configuration constants of the context-mixing compressors. The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptStaticGetterTests {

  private const string Source = """
    const TABLE = [3, 1, 4, 1, 5];
    class Logistic {
      /** @returns {int32} */
      static get Bits() { return 12; }
      static get Table() { return TABLE.slice(); }
      static scale(x) { return x * Logistic.Bits; }
    }
    class Counter {
      static count = 0;
      static get Next() { Counter.count++; return Counter.count; }
    }
    class Fresh { static get Pair() { return [1, 2]; } }
    export function pushed(n) { const t = Fresh.Pair; t.push(n); return t.length * 10 + t[2]; }
    export function scaled(n) { return Logistic.scale(n) + Logistic.Bits; }
    export function copied(n) { const t = Logistic.Table; t[0] = n; return t[0] * 10 + Logistic.Table[0]; }
    export function counted(n) { Counter.count = 0; let s = 0; for (let i = 0; i < n; i++) s += Counter.Next; return s; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("statics.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path and equivalence classes: a getter read in a static method of its class and outside it, a getter of a fresh copy
  /// at each read, whose element the caller widens to a double, a getter with an effect read none, one and three times, and one
  /// whose array the caller grows into a list.
  /// </summary>
  [TestCase("scaled", 0.0, 12.0)]
  [TestCase("scaled", 2.0, 36.0)]
  [TestCase("copied", 7.0, 73.0)]
  [TestCase("counted", 0.0, 0.0)]
  [TestCase("counted", 1.0, 1.0)]
  [TestCase("counted", 3.0, 6.0)]
  [TestCase("pushed", 4.0, 34.0)]
  public void StaticGetter_RunsAtEveryRead(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: the getter is a static method of the class, of the type it returns.</summary>
  [Test]
  public void StaticGetter_IsAStaticMethod() {
    var logistic = _imported.Module!.Types.OfType<IrClassType>().Single(type => type.Name == "Logistic");
    var bits = logistic.Methods.Single(method => method.Name == "Bits");
    Assert.That((bits.IsStatic, bits.Kind), Is.EqualTo((true, IrMethodKind.Method)));
    Assert.That(_imported.Module!.Functions.Single(function => function.Name == bits.Function).ReturnType, Is.EqualTo(IrType.I32));
  }

}
