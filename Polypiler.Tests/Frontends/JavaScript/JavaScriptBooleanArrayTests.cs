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
/// An Array of booleans is an array or a list of booleans (#2483): the step flags of enigma.js, the tables of loki97, diamond2,
/// hurricane, ibm842 and rar5. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptBooleanArrayTests {

  private const string Source = """
    const T = [true, false, true];
    export function literal(a) { const s = [a > 1, true, a === 0]; return (s[0] ? 1 : 0) + (s[1] ? 10 : 0) + (s[2] ? 100 : 0); }
    export function grown(n) { const s = []; for (let i = 0; i < n; i++) s.push(i % 2 === 0); let c = 0; for (let i = 0; i < s.length; i++) if (s[i]) c += 1; return s.length * 10 + c; }
    export function sized(n) { const s = new Array(n); for (let i = 0; i < n; i++) s[i] = false; s[n - 1] = true; return (s[0] ? 1 : 0) + (s[n - 1] ? 10 : 0) + s.length * 100; }
    export function table(i) { return T[i] ? 1 : 2; }
    function flags(a) { return [a, !a]; }
    export function returned(a) { return flags(a > 0)[1] ? 1 : 2; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("flags.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a literal of comparisons, a list pushed with none, one and four flags,
  /// <c>new Array(n)</c> of one and three flags, a table of the module at its first, middle and last index, and a returned pair.
  /// </summary>
  [TestCase("literal", 0.0, 110.0)]
  [TestCase("literal", 1.0, 10.0)]
  [TestCase("literal", 2.0, 11.0)]
  [TestCase("grown", 0.0, 0.0)]
  [TestCase("grown", 1.0, 11.0)]
  [TestCase("grown", 4.0, 42.0)]
  [TestCase("sized", 1.0, 111.0)]
  [TestCase("sized", 3.0, 310.0)]
  [TestCase("table", 0.0, 1.0)]
  [TestCase("table", 1.0, 2.0)]
  [TestCase("table", 2.0, 1.0)]
  [TestCase("returned", 0.0, 1.0)]
  [TestCase("returned", 1.0, 2.0)]
  [TestCase("returned", -1.0, 1.0)]
  public void ArrayOfBooleans_RunsAsInNode(string function, double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [argument])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence classes: the literal is an array of booleans, the pushed one a list of them.</summary>
  [Test]
  public void ElementsAreBooleans() {
    Assert.That(_imported.Module!.Functions.Single(function => function.Name == "flags").ReturnType, Is.EqualTo(IrType.Array(IrType.Bool)));
    var grown = _imported.Module!.Functions.Single(function => function.Name == "grown");
    Assert.That(grown.Locals.Any(local => local.Type == IrType.List(IrType.Bool)), Is.True);
  }

  /// <summary>Error path: a read past the end of an array of booleans, which is undefined in JavaScript, traps as a read of any other array.</summary>
  [Test]
  public void ReadPastTheEnd_Traps()
    => Assert.That(() => IrInterpreter.Call(_imported.Module!, "table", [3.0]), Throws.InstanceOf<IrTrapException>());

}
