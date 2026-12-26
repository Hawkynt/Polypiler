using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>put</c> and <c>remove</c> of a map give the value the key held before, <c>V?</c> (#2775); as a
/// statement they stay the plain store and removal. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinMapPreviousTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Put = "fun f(a: Int): String { val m = mutableMapOf(1 to \"one\"); val p = m.put(a, \"x\"); val q = m.put(a, \"y\"); return \"$p $q ${m[a]}\" }";
  private const string Remove = "fun f(a: Int): String { val m = mutableMapOf(1 to 10); val r = m.remove(a); val s = m.remove(a); return \"$r $s ${m.size}\" }";
  private const string Mixed = "fun f(a: Int): Int { val m = mutableMapOf(1 to 10); m.put(a, 5); m.remove(1); return (m.put(a, 7) ?: -1) + (m.remove(a) ?: -100) }";
  private const string Hashed = "fun f(a: Int): String { val m = HashMap<String, Int>(); val p = m.put(\"k\", a); val q = m.put(\"k\", a + 1); return \"$p $q\" }";

  // A key absent and present; put twice; removed twice; both as statements and values; a HashMap.
  [TestCase(Put, 0, "null x y")]
  [TestCase(Put, 1, "one x y")]
  [TestCase(Put, -2, "null x y")]
  [TestCase(Remove, 0, "null null 1")]
  [TestCase(Remove, 1, "10 null 0")]
  [TestCase(Remove, 3, "null null 1")]
  [TestCase(Mixed, 0, "12")]
  [TestCase(Mixed, 1, "6")]
  [TestCase(Mixed, 3, "12")]
  [TestCase(Hashed, 0, "null 0")]
  [TestCase(Hashed, 3, "null 3")]
  public void PutAndRemove_GiveThePreviousValue(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  /// <summary>As a statement the call is the plain store and removal of the IR, without a helper.</summary>
  [Test]
  public void AsAStatement_TheCallIsThePlainOperation() {
    var module = Import("fun f(a: Int): Int { val m = mutableMapOf(1 to 10); m.put(a, 5); m.remove(1); return m.size }");
    var body = IrTree.Nodes(module.Functions.Single(function => function.Name == "f").Body).ToList();
    Assert.Multiple(() => {
      Assert.That(module.Functions.Select(function => function.Name), Has.None.Contains("put").And.None.Contains("remove"));
      Assert.That(body.OfType<IrCollection>().Select(operation => operation.Op), Does.Contain(IrCollectionOp.MapPut).And.Contain(IrCollectionOp.MapRemove));
    });
  }

  /// <summary>As a value the result is the nullable value type.</summary>
  [TestCase("fun f(a: Int): Int? { val m = mutableMapOf(1 to 10); return m.put(a, 5) }")]
  [TestCase("fun f(a: Int): Int? { val m = mutableMapOf(1 to 10); return m.remove(a) }")]
  public void AsAValue_TheResultIsNullable(string source)
    => Assert.That(Import(source).Functions.Single(function => function.Name == "f").ReturnType, Is.EqualTo(IrType.Optional(IrType.I32)));

  /// <summary>A value of another type is refused as kotlinc refuses it.</summary>
  [Test]
  public void AValueOfAnotherType_IsRefused() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(a: Int): Int? { val m = mutableMapOf(1 to 10); return m.put(a, \"x\") }");
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY1601"), string.Join(Environment.NewLine, result.Diagnostics));
  }

}
