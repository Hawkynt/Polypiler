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
/// A property a class below declares, read of an object of its base class (#2437), as the instance classes of the Cipher corpus
/// read <c>this.algorithm.LC</c> through the framework's field of the base class <c>Algorithm</c>: the object is read as one of
/// the nearest class that declares it, and an object of no such class reads it as undefined (#2931). The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSubclassPropertyTests {

  private const string Source = """
    class Algorithm { constructor() { this.name = "a"; } }
    class Instance { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } }
    class Middle extends Algorithm { constructor() { super(); /** @type {int32} */ this.depth = 3; } get twice() { return this.depth * 2; } }
    class Deep extends Middle { constructor() { super(); this.depth = 5; } }
    class Other extends Algorithm { constructor() { super(); this.name = "o"; } }
    class Reader extends Instance {
      constructor(algorithm) { super(algorithm); }
      depth() { return this.algorithm.depth; }
      twice() { /** @type {Middle} */ const algorithm = this.algorithm; return algorithm.twice; }
      named() { return this.algorithm.name.length; }
    }
    function reader(n) { if (n > 0) return new Reader(new Deep()); return new Reader(new Middle()); }
    export function read(n) { const r = reader(n); return r.depth() * 100 + r.twice() + r.named(); }
    export function wrong() { return String(new Reader(new Other()).depth()); }
    """;

  private static ImportResult _imported = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("subclass.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a field and a getter the nearest declaring class has, read of an object of
  /// that class and of one below it, and a key the base class has itself, which needs no cast.
  /// </summary>
  [TestCase(0.0, 307.0)]
  [TestCase(1.0, 511.0)]
  public void PropertyOfAClassBelow_IsReadOfTheObjectAsOne(double argument, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_imported.Module!, "read", [argument])), Is.EqualTo(expected));
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(Convert.ToDouble(compiled.Method("read").Invoke(null, [argument])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: an object of no class that declares the key reads it as undefined, as JavaScript does, and never traps (#2931): the
  /// file makes an object of a class above the declaring one, so the read tests the object's class.
  /// </summary>
  [Test]
  public void ObjectOfAnotherClass_ReadsUndefined() {
    Assert.That(IrInterpreter.Call(_imported.Module!, "wrong", []), Is.EqualTo("undefined"), "interpreted");
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
    Assert.That(compiled.Method("wrong").Invoke(null, []), Is.EqualTo("undefined"), "C#");
  }

  /// <summary>
  /// Equivalence class: two classes that declare the key and derive from neither of each other are tested in turn, and the object
  /// is read as the one it is (#3556); the refusal moved to declarations of two types (<see cref="JavaScriptSiblingPropertyTests"/>).
  /// </summary>
  [TestCase(1.0, 1.0)]
  [TestCase(0.0, 2.0)]
  public void KeyOfTwoUnrelatedClasses_IsReadAsEither(double argument, double expected) {
    var imported = JavaScriptFrontend.Import("unrelated.mjs", """
      class Algorithm { constructor() { this.name = "a"; } }
      class A extends Algorithm { constructor() { super(); this.depth = 1; } }
      class B extends Algorithm { constructor() { super(); this.depth = 2; } }
      class Holder { constructor(algorithm) { /** @type {Algorithm} */ this.algorithm = algorithm; } depth() { return this.algorithm.depth; } }
      export function f(n) { if (n > 0) return new Holder(new A()).depth(); return new Holder(new B()).depth(); }
      """);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "f", [argument])), Is.EqualTo(expected));
  }

}
