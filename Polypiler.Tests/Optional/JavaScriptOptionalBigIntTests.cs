using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optional;

/// <summary>
/// BigInts that may be absent (#2850): a variable that starts as null or undefined and is given a BigInt later, tested against null
/// or undefined before it is used, as <c>asymmetric/dsa.js</c> keeps the factor a search finds. The variable is an optional
/// BigInt, and the test is one of presence, strict or loose. The expected values are node's (22).
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalBigIntTests {

  private const string Source = """
    /** @param {number} n */
    export function chosen(n) { let x = null; if (n > 0) x = BigInt(n) * 3n; return x === null ? "none" : String(x + 1n); }
    /** @param {number} n */
    export function early(n) { let x = null; if (n > 0) x = BigInt(n) * 3n; if (x === null) return "none"; return String(x + 1n); }
    /** @param {number} n */
    export function loose(n) { let x = undefined; if (n > 1) x = BigInt(n) << 40n; return x == null ? "absent" : String(x); }
    /** @param {number} n */
    export function found(n) {
      let found = null;
      for (let i = 1n; i <= 5n; i++) if (BigInt(n) % i === 0n && i > 1n) { found = i; break; }
      return found !== null ? String(found * found) : "prime";
    }
    /** @param {number} n */
    export function unguarded(n) { let x = null; if (n > 0) x = BigInt(n); return String(x + 1n); }
    /** @param {number} n */
    export function reassigned(n) { let x = null; if (n > 0) x = BigInt(n); if (x === null) return "none"; x = null; return String(x + 1n); }
    /** @param {number} n */
    export function mixed(n) { let x = null; if (n > 0) x = BigInt(n); try { return String(x * 2n); } catch (e) { return "TypeError"; } }
    """;

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("bigints.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static readonly Lazy<IrModule> _module = new(Imported);

  private static readonly Lazy<GeneratedCSharp> _compiled
    = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module.Value, CSharpProfile.Default)[0].Content, false));

  private static void AssertText(string function, double n, string expected) {
    Assert.That(IrInterpreter.Call(_module.Value, function, [n]), Is.EqualTo(expected), "interpreted");
    Assert.That(_compiled.Value.Method(function).Invoke(null, [n]), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and the absent case: a choice on the strict test of null, either branch.</summary>
  [TestCase(4.0, "13")]
  [TestCase(0.0, "none")]
  public void AChoiceOnTheTestOfNull_ReadsThePresentBigInt(double n, string expected) => AssertText("chosen", n, expected);

  /// <summary>Equivalence class: an early return on the test of null, after which the BigInt is present.</summary>
  [TestCase(4.0, "13")]
  [TestCase(0.0, "none")]
  public void AnEarlyReturnOnTheTestOfNull_LeavesItPresent(double n, string expected) => AssertText("early", n, expected);

  /// <summary>
  /// Equivalence class and boundaries: a variable that starts undefined, tested loosely against null; the store is guarded by n &gt; 1,
  /// so 1 is just outside, 2 just inside, and a negative number far outside.
  /// </summary>
  [TestCase(2.0, "2199023255552")]
  [TestCase(1.0, "absent")]
  [TestCase(-3.0, "absent")]
  public void ALooseTestOfNull_IsOneOfPresence(double n, string expected) => AssertText("loose", n, expected);

  /// <summary>Equivalence class: the factor a search finds, null where it finds none, as dsa.js keeps it.</summary>
  [TestCase(9.0, "9")]
  [TestCase(25.0, "25")]
  [TestCase(7.0, "prime")]
  [TestCase(1.0, "prime")]
  public void AFoundFactor_IsTheBigIntOrNull(double n, string expected) => AssertText("found", n, expected);

  /// <summary>
  /// Error path: a BigInt that may be null beside a present one traps where it is null, into the catch, as node throws its TypeError
  /// for null * 2n there; where it is present it computes.
  /// </summary>
  [TestCase(3.0, "6")]
  [TestCase(0.0, "TypeError")]
  public void ABigIntThatMayBeNull_BesideAPresentOne_ThrowsWhereItIsNull(double n, string expected) => AssertText("mixed", n, expected);

  /// <summary>
  /// Error paths and boundaries: with no test, and behind a test the code assigns null after, the BigInt beside 1n traps exactly where
  /// node throws its TypeError, and computes where it is present.
  /// </summary>
  [TestCase("unguarded", 2.0, "3", false)]
  [TestCase("unguarded", 0.0, null, true)]
  [TestCase("reassigned", 0.0, "none", false)]
  [TestCase("reassigned", 2.0, null, true)]
  public void ABigIntThatMayBeNull_TrapsWhereNodeThrows(string function, double n, string? expected, bool throws) {
    if (throws) {
      Assert.That(() => IrInterpreter.Call(_module.Value, function, [n]), Throws.Exception, "interpreted");
      Assert.That(() => _compiled.Value.Method(function).Invoke(null, [n]), Throws.Exception, "C#");
    } else {
      AssertText(function, n, expected!);
    }
  }

  /// <summary>
  /// Error path: two BigInts that may both be null in arithmetic are refused by name: node makes the Number 0 of null * null, which no
  /// trap and no BigInt matches.
  /// </summary>
  [TestCase("export function both(n) { let x = null; let y = null; if (n > 0) { x = BigInt(n); y = 2n; } return String(x * y); }")]
  public void TwoBigIntsThatMayBothBeNull_AreRefusedByName(string function) {
    var result = JavaScriptFrontend.Import("refused.mjs", "/** @param {number} n */\n" + function + "\n");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("bigint or null as a bigint"));
  }

  /// <summary>
  /// Error path in Rust: the crate's BigInt is no Copy, so the untested unwrap of an optional one clones it out of its Option, where
  /// the unwrap of a value copies.
  /// </summary>
  [Test]
  public void RustClonesAnUntestedBigIntOutOfItsOption() {
    var text = RustCrates.ModuleText(RustCrates.Emit(_module.Value));
    Assert.That(text, Does.Contain("fn ply_value_cloned<T: Clone>(value: &Option<T>) -> T {\n    value.as_ref().expect(\"MissingValue\").clone()\n}"));
    Assert.That(text, Does.Contain("ply_value_cloned(&x.clone())"));
  }

  /// <summary>
  /// Equivalence classes: what node computes of a BigInt that may be absent without a TypeError - the comparisons, which take null as 0,
  /// the truth of it - and the count of a shift, which throws where it is null.
  /// </summary>
  [TestCase("let x = null; if (n > 0) x = BigInt(n); return String(x < 1n) + String(x >= 0n) + String(1n > x);", 0.0, "truetruetrue")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); return String(x < 1n) + String(x >= 0n) + String(1n > x);", 1.0, "falsetruefalse")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n - 1); return x ? \"true\" : \"false\";", 0.0, "false")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n - 1); return x ? \"true\" : \"false\";", 1.0, "false")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n - 1); return x ? \"true\" : \"false\";", 2.0, "true")]
  [TestCase("let x = undefined; if (n > 0) x = BigInt(n); return !x ? \"none\" : \"some\";", 0.0, "none")]
  [TestCase("let x = undefined; if (n > 0) x = BigInt(n); return !x ? \"none\" : \"some\";", 1.0, "some")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); if (n > 1) x = undefined; return x ? \"some\" : \"none\";", 1.0, "some")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); if (n > 1) x = undefined; return x ? \"some\" : \"none\";", 2.0, "none")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); try { return String(1n << x); } catch (e) { return \"TypeError\"; }", 0.0, "TypeError")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); try { return String(1n << x); } catch (e) { return \"TypeError\"; }", 3.0, "8")]
  [TestCase("let x = null; if (n > 0) x = BigInt(n); return x === null ? \"none\" : String(1n << x);", 3.0, "8")]
  public void ABigIntThatMayBeAbsent_ComparesAndTestsAsNodeDoes(string body, double n, string expected)
    => Assert.That(IrInterpreter.Call(Of(body), "f", [n]), Is.EqualTo(expected));

  /// <summary>Error path: undefined is a NaN to a comparison, which no BigInt is, so the comparison is refused by name.</summary>
  [Test]
  public void AComparisonOfABigIntThatMayBeUndefined_IsRefusedByName()
    => Assert.That(JavaScriptFrontend.Import("refused.mjs", Function("let x = undefined; if (n > 0) x = BigInt(n); return String(x < 1n);")).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.Contains("x as a number, which may be undefined"));

  /// <summary>
  /// Boundaries of the proof an early return gives: a strict test of the absent value that never reaches the variable proves nothing,
  /// and neither does any test of a variable that a closure or a pattern assigns after it. The Numbers were read right before the
  /// guard narrowed them, and node makes a NaN of undefined + 1.
  /// </summary>
  [TestCase("let x = undefined; if (n > 0) x = n; if (x === null) return \"none\"; return String(x + 1);", 0.0, "NaN")]
  [TestCase("let x = undefined; if (n > 0) x = n; if (x === null) return \"none\"; return String(x + 1);", 1.0, "2")]
  [TestCase("let x = undefined; if (n > 0) x = n; return x === null ? \"none\" : String(x + 1);", 0.0, "NaN")]
  [TestCase("let x = undefined; if (n > 0) x = n; if (x === undefined) return \"none\"; g(); return String(x + 1); function g() { x = undefined; }", 1.0, "NaN")]
  [TestCase("let x = undefined; const g = () => { x = undefined; return 1; }; if (n > 0) x = n; return x !== undefined ? String(g() + x) : \"none\";", 1.0, "NaN")]
  [TestCase("let x = undefined; const g = () => { const h = () => { x = undefined; }; h(); return 1; }; if (n > 0) x = n; return x !== undefined ? String(g() + x) : \"none\";", 1.0, "NaN")]
  [TestCase("let x = undefined; let y = 0; if (n > 0) x = n; if (x === undefined) return \"none\"; [x, y] = [undefined, 1]; return String(x + y);", 1.0, "NaN")]
  [TestCase("let x = undefined; if (n > 0) x = n; if (x === undefined) return \"none\"; return String(x + 1);", 0.0, "none")]
  [TestCase("let x = undefined; if (n > 0) x = n; if (x === undefined) return \"none\"; return String(x + 1);", 1.0, "2")]
  public void AGuardProvesOnlyWhatItTests(string body, double n, string expected)
    => Assert.That(IrInterpreter.Call(Of(body), "f", [n]), Is.EqualTo(expected));

  /// <summary>Error path: a BigInt that is null where a strict test asks for undefined is not proven present, and traps beside 1n.</summary>
  [Test]
  public void ATestOfTheOtherAbsentValue_LeavesTheTrap() {
    var module = Of("let x = null; if (n > 0) x = BigInt(n); if (x === undefined) return \"none\"; return String(x + 1n);");
    Assert.That(IrInterpreter.Call(module, "f", [1.0]), Is.EqualTo("2"));
    Assert.That(() => IrInterpreter.Call(module, "f", [0.0]), Throws.Exception);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "f").Body).OfType<IrUnwrap>().Where(unwrap => unwrap.Type.IsBigInt), Is.Not.Empty.And.All.Property(nameof(IrUnwrap.IsTested)).False);
  }

  /// <summary>
  /// Error path: a BigInt both null and undefined reach has no struct to hold it yet, so a target that needs one refuses it by name;
  /// JavaScript, which holds both itself, writes it.
  /// </summary>
  [TestCase("csharp", false)]
  [TestCase("python", false)]
  [TestCase("rust", false)]
  [TestCase("cpp", false)]
  [TestCase("javascript", true)]
  public void ABigIntBothAbsentValuesReach_IsWrittenOrRefusedByName(string target, bool written) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-" + Guid.NewGuid().ToString("N"));
    try {
      using var error = new StringWriter();
      var module = Of("let x = null; if (n > 0) x = BigInt(n); if (n > 1) x = undefined; if (x == null) return \"none\"; return String(x + 1n);");
      var options = new Dictionary<string, string> { ["--to"] = target, ["--output"] = directory };
      Assert.That(TranslateCommand.Emit(module, options, TextWriter.Null, error), Is.EqualTo(written ? 0 : TranslateCommand.UnsupportedConstruct));
      Assert.That(error.ToString(), written ? Is.Empty : Does.Contain($"PLY0103: 'bigint?{{null|undefined}}', an optional of several missing values, cannot be written by the {target} backend"));
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }
  }

  private static string Function(string body) => "/** @param {number} n */\nexport function f(n) { " + body + " }\n";

  private static IrModule Of(string body) {
    var result = JavaScriptFrontend.Import("snippet.mjs", Function(body));
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  /// <summary>Python, Perl and Rust write the module.</summary>
  [Test]
  public void EveryTarget_WritesTheModule() {
    var module = _module.Value;
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(IrBlockValues.Lower(module, IrBlockValueForms.Lambda)), Is.Empty);
    Assert.That(RustEmitter.Check(RustEmitter.Legalize(module, () => PrecomputedImplementations.Module, RustProfile.Default), RustProfile.Default), Is.Empty);
  }
}
