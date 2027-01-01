using System.Diagnostics;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Types written inside expressions, which the frontend has bound alone (#3683), against the compiler's own full
/// binding of the same nodes.
/// </summary>
[TestFixture]
public sealed class CSharpWrittenTypeTests {

  private static (SemanticModel Model, ExpressionSyntax[] Rows) Table(string row, int rows) {
    var tree = CSharpSyntaxTree.ParseText($$"""
      using Al = System.Int32;
      class D<T> {
        enum Kind { X }
        class N { public class A { } public class G<U> { } }
        class A { public A(object a, int b) { } }
        static readonly A[] Table = { {{string.Join(", ", Enumerable.Repeat(row, rows))}} };
      }
      """);
    var compilation = CSharpCompilation.Create("Table", [tree], [RuntimeReferences.Of(typeof(object).Assembly.Location)], new(OutputKind.DynamicallyLinkedLibrary));
    Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error), Is.Empty);
    return (compilation.GetSemanticModel(tree), [.. tree.GetRoot().DescendantNodes().OfType<InitializerExpressionSyntax>().First().Expressions]);
  }

  /// <summary>Test design 1 to 3: every expression of a row, the types in it among them.</summary>
  [TestCase("new A(4, (short)3)")]
  [TestCase("new A(new short[] { 1, 2 }, (int)default(Kind))")]
  [TestCase("new A(new N.A(), (int)(Kind)3)")]
  [TestCase("new A(new N.G<T>(), sizeof(int))")]
  [TestCase("new A(new N.G<N.A[]>(), (Al)3L)")]
  [TestCase("new A(typeof(System.Int32), sizeof(global::System.Int32))")]
  [TestCase("new A(typeof(N.G<>), default((int, Kind)).Item1)")]
  [TestCase("new A(new int?(3), int.MaxValue)")]
  [TestCase("new A(new int[2][], ((System.Func<int, int>)null)(1))")]
  [TestCase("new A((object)(int?)3, nameof(N.A).Length)")]
  [TestCase("new A(4 is int, (int)Kind.X)")]
  [TestCase("new(new System.Collections.Generic.List<string>(), 2)")]
  public void AWrittenType_IsTheOneOfTheFullBinding(string row) {
    var (model, rows) = Table(row, 2);
    var bound = new BoundModel(model);
    Assert.Multiple(() => {
      foreach (var node in rows[1].DescendantNodesAndSelf().OfType<ExpressionSyntax>()) {
        Assert.That(bound.GetSymbolInfo(node).Symbol, Is.EqualTo(model.GetSymbolInfo(node).Symbol).Using<ISymbol>(SymbolEqualityComparer.Default), $"the symbol of {node}");
        Assert.That(bound.GetTypeInfo(node).Type, Is.EqualTo(model.GetTypeInfo(node).Type).Using<ISymbol>(SymbolEqualityComparer.Default), $"the type of {node}");
        Assert.That(bound.GetTypeInfo(node).ConvertedType, Is.EqualTo(model.GetTypeInfo(node).ConvertedType).Using<ISymbol>(SymbolEqualityComparer.Default), $"the converted type of {node}");
      }
    });
  }

  /// <summary>Test design 4: the types of every row cost less than the full binding of a tenth of them, on any machine.</summary>
  [Test]
  public void ATableOfObjects_IsNotBoundOncePerType() {
    var (model, rows) = Table("new A((short)4, 3)", 600);
    var types = rows.SelectMany(row => row.DescendantNodes().OfType<TypeSyntax>()).ToList();
    var bound = new BoundModel(model);
    var clock = Stopwatch.StartNew();
    foreach (var type in types)
      bound.GetSymbolInfo(type);

    var alone = clock.Elapsed;
    clock.Restart();
    foreach (var type in types.Take(types.Count / 10))
      model.GetSymbolInfo(type);

    Assert.That(alone, Is.LessThan(clock.Elapsed));
  }

}
