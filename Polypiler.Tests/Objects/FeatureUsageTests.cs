using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Features;
using Polypiler.Core.Types.Features;

namespace Polypiler.Tests.Objects;

/// <summary>
/// <see cref="FeatureUsage.Collect"/> (#150): the features a module uses, read from its IR. C# sources
/// imported by the real frontend give the nodes a frontend makes; modules built by hand give the
/// nodes no C# construct of the frontend's subset makes. Every feature reported is registered.
/// </summary>
[TestFixture]
public sealed class FeatureUsageTests {

  private static IrModule Import(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return result.Module!;
  }

  private static string[] Collect(string source) => [.. FeatureUsage.Collect(Import(source))];

  private static IrFunction Function(params IrStmt[] statements) => new("F", true, IrType.Void, [], [], new IrBlock(statements));

  private static string[] Collect(params IrStmt[] statements) => [.. FeatureUsage.Collect(new IrModule("M", [Function(statements)]))];

  /// <summary>Test design 4.</summary>
  [Test]
  public void AModuleWithoutFunctions_UsesNothing() => Assert.That(FeatureUsage.Collect(new IrModule("M", [])), Is.Empty);

  [Test]
  public void PlainArithmetic_UsesNothing()
    => Assert.That(Collect("public static class C { public static int F(int a, int b) { var s = 0; for (var i = 0; i < a; ++i) s += b; return s; } }"), Is.Empty);

  [Test]
  public void TheResult_IsOrdinalAndNamesOnlyRegisteredFeatures() {
    var used = FeatureUsage.Collect(Import("""
      using System;
      public interface IShape { int Area(); }
      public abstract class Base : IShape { public abstract int Area(); public virtual int Sides() => 0; }
      public sealed class Square : Base { private readonly int _s; public Square(int s) { _s = s; } public override int Area() => _s * _s; public override int Sides() => 4; }
      public static class C {
        public static int F(int n) {
          IShape shape = new Square(n);
          Base b = new Square(n + 1);
          Func<int, int> twice = x => x * 2;
          var total = 0;
          try { total = shape.Area() + b.Sides() + twice(n); } finally { total += 1; }
          return total;
        }
      }
      """));
    var registry = FeatureRegistryTests.LoadShipped();
    Assert.Multiple(() => {
      Assert.That(used.KeyComparer, Is.EqualTo(System.StringComparer.Ordinal));
      Assert.That(used, Is.Ordered.Using((System.Collections.IComparer)System.StringComparer.Ordinal));
      Assert.That(used.Where(name => !registry.TryGet(name, out _)), Is.Empty);
      Assert.That(used, Is.SupersetOf(new[] { "abstract-class", "class", "closure", "finally", "inheritance", "interface-dispatch", "virtual-dispatch" }));
    });
  }

  [TestCase("public sealed class P { public int X; } public static class C { public static int F() => new P().X; }", "class")]
  [TestCase("public class A { } public sealed class B : A { } public static class C { public static int F() { A a = new B(); return a == null ? 0 : 1; } }", "class, inheritance")]
  [TestCase("public abstract class A { public abstract int G(); } public static class C { public static int F(A a) => a.G(); }", "abstract-class, virtual-dispatch")]
  [TestCase("public interface I { int G(); } public static class C { public static int F(I i) => i.G(); }", "interface-dispatch")]
  [TestCase("public static class C { public static int F(int n) { System.Func<int, int> g = x => x + n; return g(1); } }", "closure")]
  [TestCase("public interface I { } public sealed class A : I { } public static class C { public static int F(I i) => i is A ? 1 : 0; }", "pattern-matching")]
  [TestCase("public static class C { private static int _count; public static int F() { _count++; return _count; } }", "static-storage")]
  [TestCase("public static class C { public static int F(int n) { try { return 10 / n; } catch (System.DivideByZeroException) { return 0; } } }", "exception-hierarchy")]
  [TestCase("public static class C { public static int F(int n) { try { return 10 / n; } catch (System.DivideByZeroException) when (n == 0) { return 0; } } }", "exception-filter, exception-hierarchy")]
  [TestCase("public static class C { public static int F(int n) { try { n += 1; } finally { n += 2; } return n; } }", "finally")]
  [TestCase("public static class C { private static System.Collections.Generic.IEnumerable<int> G() { yield return 1; } public static int F() { var s = 0; foreach (var v in G()) s += v; return s; } }", "generator")]
  [TestCase("public static class C { public static async System.Threading.Tasks.Task<int> F(int n) { return await System.Threading.Tasks.Task.FromResult(n); } }", "async-await")]
  [TestCase("public sealed class R : System.IDisposable { public void Dispose() { } } public static class C { public static int F() { using (var r = new R()) { return 1; } } }", "class, resource-scope")]
  public void AConstruct_IsReportedByItsFeature(string source, string features)
    => Assert.That(string.Join(", ", Collect(source)), Is.EqualTo(features));

  /// <summary>A lambda's body is walked as the statements of its function, at any depth.</summary>
  [Test]
  public void TheBodyOfALambda_IsWalked() {
    var source = "public static class C { public static int F(int n) { System.Func<int, System.Func<int, int>> g = a => b => { try { return a / b; } finally { n++; } }; return g(1)(n); } }";
    Assert.That(Collect(source), Is.EqualTo(new[] { "closure", "finally" }));
  }

  /// <summary>Test design 10: two nodes of the same feature are one entry.</summary>
  [Test]
  public void TwoGeneratorNodes_AreOneEntry() {
    var sequence = IrType.Sequence(IrType.I32, true);
    var values = new IrLocal("values", sequence);
    Assert.That(Collect(new IrYield(new IrConst(IrType.I32, 1)), new IrYieldFrom(new IrLocalRef(values)), new IrYieldBreak()), Is.EqualTo(new[] { "generator" }));
  }

  [Test]
  public void ATaggedUnion_IsReportedFromEachOfItsNodes() {
    var union = IrType.Union(IrType.I32, IrType.F64);
    var made = new IrUnionOf(union, 0, new IrConst(IrType.I32, 1));
    Assert.Multiple(() => {
      Assert.That(Collect(new IrExprStmt(made)), Is.EqualTo(new[] { "tagged-union" }));
      Assert.That(Collect(new IrExprStmt(new IrUnionTagOf(new IrLocalRef(new IrLocal("u", union))))), Is.EqualTo(new[] { "tagged-union" }));
      Assert.That(Collect(new IrExprStmt(new IrUnionValue(new IrLocalRef(new IrLocal("u", union)), 1))), Is.EqualTo(new[] { "tagged-union" }));
    });
  }

  [Test]
  public void ADynamicValue_IsReportedFromEachOfItsNodes() {
    var variant = new IrLocalRef(new IrLocal("v", IrType.Variant));
    Assert.Multiple(() => {
      Assert.That(Collect(new IrExprStmt(new IrVariantOf(IrVariantTag.Empty, null))), Is.EqualTo(new[] { "dynamic-type" }));
      Assert.That(Collect(new IrExprStmt(new IrVariantTagOf(variant))), Is.EqualTo(new[] { "dynamic-type" }));
      Assert.That(Collect(new IrExprStmt(new IrVariantValue(variant, IrVariantTag.I32))), Is.EqualTo(new[] { "dynamic-type" }));
    });
  }

  [Test]
  public void AGlobalOfTheModule_IsStaticStorage() {
    var module = new IrModule("M", []) { Globals = [new IrGlobal("g", IrType.I32, null)] };
    Assert.That(FeatureUsage.Collect(module), Is.EqualTo(new[] { "static-storage" }));
  }

  [Test]
  public void AnInstantiationOfAGenericDefinition_IsAGenericType() {
    var function = Function() with { Origin = new IrGenericOrigin("Id", ["T"], [IrType.I32], []) };
    Assert.That(FeatureUsage.Collect(new IrModule("M", [function])), Is.EqualTo(new[] { "generic-type" }));
  }

  [Test]
  public void AnAsyncValueTheIrMakes_IsAsyncAwait()
    => Assert.That(Collect(new IrExprStmt(new IrAsync(IrAsyncOp.Completed, IrType.Async(IrType.Void), []))), Is.EqualTo(new[] { "async-await" }));

  [Test]
  public void TheNamesUsed_AreTheGeneratedConstants()
    => Assert.That(new[] { FeatureNames.Generator, FeatureNames.TaggedUnion, FeatureNames.AsyncAwait }, Is.EqualTo(new[] { "generator", "tagged-union", "async-await" }));

  [Test]
  public void ANullModule_IsRefused() => Assert.That(() => FeatureUsage.Collect(null!), Throws.ArgumentNullException);

}
