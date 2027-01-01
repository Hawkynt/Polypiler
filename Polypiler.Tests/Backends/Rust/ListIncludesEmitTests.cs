using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// JavaScript's <c>includes</c>, SameValueZero: the equality .NET's <c>Contains</c> has, a NaN finding a NaN, an
/// object found by its identity - written as <c>Contains</c> is; a value object, which has no identity, refused.
/// </summary>
[TestFixture]
public sealed class ListIncludesEmitTests {

  private const string Source = """
    /** @param {number} x @returns {boolean} */
    export function f(x) { const a = [1, 2.5]; a.push(x); return a.includes(x * 2); }
    /** @param {number} k @returns {boolean} */
    export function g(k) { const sizes = [16, 24, 32]; sizes.push(k | 0); return sizes.includes(k | 0); }
    class P { constructor(v) { this.v = v; } }
    /** @returns {boolean} */
    export function h() { const p = new P(1); const list = [p]; list.push(new P(2)); return list.includes(p); }
    """;

  private static string Emitted() => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("includes.mjs", Source).Module!));

  [Test]
  public void IncludesOfFloats_FindsANaN() => Assert.That(Emitted(), Does.Contain(".any(|element| ply_same_value_f64(*element, x * 2.0))"));

  [Test]
  public void IncludesOfIntegers_IsContains() => Assert.That(Emitted(), Does.Contain("sizes.contains(&"));

  [Test]
  public void IncludesOfObjects_ComparesTheirIdentity() => Assert.That(Emitted(), Does.Contain("list.iter().any(|element| Rc::ptr_eq(element, &p))"));

  /// <summary>The search of a list of records, which only JavaScript's frontend could ask by identity: the C# <c>Contains</c> made <c>includes</c>.</summary>
  [Test]
  public void IncludesOfAValueObject_IsRefused() {
    var module = PrototypeFixture.Import("Snippet.cs", "public sealed record Point(int X); public static class S { public static bool F(Point p) { var l = new System.Collections.Generic.List<Point> { p }; return l.Contains(p); } }");
    var includes = module with { Functions = [.. module.Functions.Select(function => function with { Body = Block(function.Body) })] };
    Assert.That(RustCrates.Check(includes).Select(problem => problem.Message), Has.Some.Contain("'the identity of a value object a list searches for'"));

    static IrBlock Block(IrBlock block) => new([.. block.Statements.Select(Statement)]);
    static IrStmt Statement(IrStmt statement) => statement is IrBlock block ? Block(block) : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(Block)]);
    static IrExpr Expression(IrExpr expression) => expression is IrCollection { Op: IrCollectionOp.ListContains } search
      ? search with { Op = IrCollectionOp.ListIncludesSameValueZero, Arguments = [.. search.Arguments.Select(Expression)] }
      : IrTree.With(expression, [.. IrTree.Operands(expression).Select(Expression)]);
  }

}
