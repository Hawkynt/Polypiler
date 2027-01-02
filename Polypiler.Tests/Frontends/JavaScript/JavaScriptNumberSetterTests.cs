using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A setter JSDoc states a BigInt of that takes a Number too, as <c>BigInt</c> of it (#4775; random/self-shrinking-generator.js,
/// blum-micali.js, blumblumshub.js): C# gets a method <c>set_k_number</c> of a double beside the property, the setter of
/// JavaScript converts the Number itself. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptNumberSetterTests {

  private const string Source = """
    export class G {
      constructor() { /** @type {BigInt} */ this._p = 1n; /** @type {BigInt} */ this._q = 1n; }
      /** @param {BigInt} v - a number too */
      set p(v) { if (typeof v === 'number') { this._p = BigInt(v); } else if (typeof v === 'bigint') { this._p = v; } else { throw new Error('x'); } }
      /** @returns {BigInt} */
      get p() { return this._p; }
      /** @param {BigInt} value */
      set q(value) { if (typeof value === 'number') value = BigInt(value); this._q = value * 2n; }
      /** @returns {BigInt} */
      get q() { return this._q; }
    }
    /** @returns {boolean} */
    export function run() { const g = new G(); g.p = 59n; g.q = 7n; return g.p === 59n && g.q === 14n; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("setter.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string[] NumberMethods(string source)
    => [.. Imported(source).Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => method.IsSpecialisation).Select(method => method.Name)];

  private static string JavaScript(IrModule module) {
    var legalized = JavaScriptEmitter.Legalize(module, () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate);
    Assert.That(JavaScriptEmitter.Check(legalized, JavaScriptProfile.Default), Is.Empty);
    return JavaScriptEmitter.Emit(legalized, JavaScriptProfile.Default).Single().Content;
  }

  private static Type Compiled() {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Imported(Source), CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("run").Invoke(null, []), Is.True, "the calls of the file pass BigInts");
    return compiled.Method("run").Module.GetTypes().Single(type => type.Name == "G");
  }

  /// <summary>Happy path and boundaries in C#: a Number from outside is the BigInt of its value, a BigInt goes to the property.</summary>
  [TestCase(59d, "59")]
  [TestCase(0d, "0")]
  [TestCase(-1d, "-1")]
  [TestCase(9007199254740992d, "9007199254740992")]
  [TestCase(18446744073709551616d, "18446744073709551616")]
  public void CSharp_TakesANumberByAMethodBesideTheProperty(double number, string node) {
    var type = Compiled();
    var made = Activator.CreateInstance(type)!;
    type.GetMethod("set_p_number")!.Invoke(made, [number]);
    type.GetMethod("set_q_number")!.Invoke(made, [number]);
    Assert.That(type.GetProperty("p")!.GetValue(made), Is.EqualTo(BigInteger.Parse(node)));
    Assert.That(type.GetProperty("q")!.GetValue(made), Is.EqualTo(BigInteger.Parse(node) * 2));
    type.GetProperty("p")!.SetValue(made, new BigInteger(7));
    Assert.That(type.GetProperty("p")!.GetValue(made), Is.EqualTo(new BigInteger(7)));
  }

  /// <summary>Error path: a Number that is no integer is the error <c>BigInt</c> of it is in node, before the setter stores anything.</summary>
  [TestCase(1.5)]
  [TestCase(double.NaN)]
  [TestCase(double.PositiveInfinity)]
  public void ANumberThatIsNoInteger_ThrowsAndStoresNothing(double number) {
    var type = Compiled();
    var made = Activator.CreateInstance(type)!;
    var thrown = Assert.Throws<TargetInvocationException>(() => type.GetMethod("set_p_number")!.Invoke(made, [number]))!;
    Assert.That(thrown.InnerException, Is.InstanceOf<ArithmeticException>());
    Assert.That(type.GetProperty("p")!.GetValue(made), Is.EqualTo(BigInteger.One));
  }

  /// <summary>Happy path of JavaScript: the setter converts the Number, and the class has no method the source lacks.</summary>
  [Test]
  public void JavaScript_KeepsOneSetter() {
    var text = JavaScript(Imported(Source));
    Assert.That(text, Does.Contain("  set p(v) {\n    if (typeof v === \"number\") {\n      this.p = ").And.Contain("  set q(value) {\n    if (typeof value === \"number\") {\n      this.q = "));
    Assert.That(text, Does.Not.Contain("_number"));
  }

  /// <summary>End to end: a caller of the source and of its translation to JavaScript stores the same Numbers and BigInts and reads the same.</summary>
  [Test, Category("EndToEnd")]
  public void ACallerOfTheJavaScript_GetsWhatNodeGivesOfTheSource() {
    const string Caller = """

      const g = new G(), seen = [];
      for (const value of [59, 59n, 0, -1, 2 ** 53, 2 ** 64, 1.5, NaN, Infinity]) {
        try { g.p = value; g.q = value; } catch (error) { seen.push(error instanceof RangeError); }
        seen.push(String(g.p), typeof g.p, String(g.q), typeof g.q);
      }
      console.log(seen.join());
      """;
    var directory = Directory.CreateTempSubdirectory("setter-").FullName;
    try {
      File.WriteAllText(Path.Combine(directory, "source.mjs"), Source + Caller);
      File.WriteAllText(Path.Combine(directory, "translated.mjs"), JavaScript(Imported(Source)) + Caller);
      var node = Node(directory, "source.mjs");
      Assert.That(node, Does.StartWith("59,bigint,118,bigint,59,bigint,118,bigint,0,bigint"));
      Assert.That(Node(directory, "translated.mjs"), Is.EqualTo(node));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static string Accessors(string setter, string parameter = "@param {BigInt} v", string members = "", string after = "", string before = "") => $$"""
    {{before}}
    export class G {
      constructor() { /** @type {BigInt} */ this._p = 1n; }
      /** {{parameter}} */
      set p(v) { {{setter}} }
      /** @returns {BigInt} */
      get p() { return this._p; }
      {{members}}
    }
    {{after}}
    """;

  private const string Both = "if (typeof v === 'number') this._p = BigInt(v); else if (typeof v === 'bigint') this._p = v;";

  /// <summary>Equivalence classes of the forms that take a Number as the BigInt of it: with and without a second test, a block, <c>==</c>, a lower-case type.</summary>
  [TestCase(Both, "@param {BigInt} v")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(v); else this._p = v;", "@param {bigint} v")]
  [TestCase("if (typeof v == 'number') { v = BigInt(v); } this._p = v;", "@param {BigInt} v")]
  public void ASetterThatConvertsANumber_HasTheMethod(string setter, string parameter)
    => Assert.That(NumberMethods(Accessors(setter, parameter)), Is.EqualTo(new[] { "set_p_number" }));

  /// <summary>Equivalence classes of the setters that get no method, and import as before: one that tells a Number apart, or whose name is taken.</summary>
  [TestCase("if (typeof v === 'number') this._p = BigInt(v) + 1n; else this._p = v;", TestName = "NoMethod_TheNumberBranchComputesMore")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(v); else this._p = v + 1n;", TestName = "NoMethod_TheBigIntBranchComputesMore")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(7); else this._p = v;", TestName = "NoMethod_AnotherValueIsConverted")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(v);", TestName = "NoMethod_ABigIntIsIgnored")]
  [TestCase("if (typeof v === 'number') v = BigInt(v); else this._p = v;", TestName = "NoMethod_TheConvertedNumberIsNotStored")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(v); else { this._p = v; this._p = v; }", TestName = "NoMethod_TwoStatements")]
  [TestCase("if (typeof v === 'number') this._p = BigInt(v); else throw new Error('x');", TestName = "NoMethod_ABigIntThrows")]
  [TestCase("if (typeof v === 'bigint') this._p = v;", TestName = "NoMethod_NoTestOfANumber")]
  [TestCase("this._p = 2n; if (typeof v === 'number') v = BigInt(v); this._p = v;", TestName = "NoMethod_AStatementBeforeTheTest")]
  [TestCase("this._p = v;", TestName = "NoMethod_NoTest")]
  public void ASetterThatTellsANumberApart_HasNoMethod(string setter) => Assert.That(NumberMethods(Accessors(setter)), Is.Empty);

  /// <summary>Boundary: a member of the method's name in the class, above it or below it is kept, and no second one is made.</summary>
  [TestCase("/** @returns {int32} */ set_p_number() { return 4; }", "", TestName = "NameTaken_ByAMethodOfTheClass")]
  [TestCase("static set_p_number = 4;", "", TestName = "NameTaken_ByAStaticField")]
  [TestCase("", "export class H extends G { /** @returns {int32} */ set_p_number() { return 4; } }", TestName = "NameTaken_ByAClassBelow")]
  public void ATakenName_IsLeftToItsMember(string members, string after) => Assert.That(NumberMethods(Accessors(Both, members: members, after: after)), Is.Empty);

  /// <summary>Error path: a setter a derived class overrides and the one that overrides it get no method, as the other may tell a Number apart.</summary>
  [Test]
  public void AnOverriddenSetter_HasNoMethod()
    => Assert.That(NumberMethods(Accessors(Both, after: $"export class H extends G {{ /** @param {{BigInt}} v */ set p(v) {{ {Both} }} /** @returns {{BigInt}} */ get p() {{ return this._p; }} }}")), Is.Empty);

  /// <summary>Error path: a function of the file named BigInt is not the one that converts.</summary>
  [Test]
  public void AFunctionNamedBigInt_IsNotTheConversion()
    => Assert.That(NumberMethods(Accessors(Both, before: "/** @param {BigInt} x @returns {BigInt} */ function BigInt(x) { return x + 1n; }")), Is.Empty);

  private static string Node(string directory, string script) {
    var start = new ProcessStartInfo("node") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    start.ArgumentList.Add(script);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    return output.Trim();
  }

}
