using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// The views PowerBASIC writes: a view that one operation takes as soon as it is made, of an array a local,
/// a field or a global names. A copy between two such views is <c>ArrayCopy</c> after the length test of
/// <c>CopyTo</c>, a fill a loop over the part, and a view made into an array a new array the part is copied
/// into. Each part is tested as <c>AsSpan</c> tests it - a start or a length outside the array throws an
/// argument out of range - before anything is read. Any other view stays and is refused by name.
/// </summary>
public static class PowerBasicViews {

  /// <summary>The module with its views of arrays written as copies and loops; the same module when it holds none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var functions = module.Functions.Select(function => {
      var rewriting = new Rewriting();
      var body = rewriting.Block(function.Body);
      if (rewriting.Temporaries.Count == 0)
        return function;

      changed = true;
      return function with { Locals = function.Locals.Concat(rewriting.Temporaries).ToList(), Body = body };
    }).ToList();
    return changed ? module with { Functions = functions } : module;
  }

  /// <summary>An array, the start of a part of it and the part's length, each an expression read more than once.</summary>
  private sealed record Part(IrExpr Array, IrExpr Start, IrExpr Length);

  private sealed class Rewriting {

    public List<IrLocal> Temporaries { get; } = [];

    public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewCopy, Arguments: [var source, var target] } } when Of(source) is { } from && Of(target) is { } to:
          return this.Copy(from, to);
        case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewFill, Arguments: [var view, var value] } } when Of(view) is { } filled:
          return this.Fill(filled, this.Expression(value));
        case IrBlock block:
          return this.Block(block);
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);
    }

    private IrExpr Expression(IrExpr expression) {
      // A lambda keeps its views: its body is a function of its own, which the backend refuses.
      if (expression is IrLambda)
        return expression;

      var operands = IrTree.Operands(expression);
      var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
      // An array made of a part may also be of an element of an array of arrays, read again as a name is: state[i].slice() (#3781).
      return rebuilt is IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [var view] } made && Of(view, true) is { } part ? this.ToArray(part, made.Type) : rebuilt;
    }

    /// <summary>
    /// The part a view of an array names, when the bounds are 32-bit integers and the array is a name read again
    /// without effect - or, with <paramref name="elements"/>, an element of an array or a list such a name holds.
    /// </summary>
    private static (IrExpr Array, IrExpr? Start, IrExpr? Length)? Of(IrExpr view, bool elements = false) {
      // A slice of a view of a whole array is the part it names, tested as the slice tests it (#3742).
      if (view is IrIntrinsic { Op: IrIntrinsicOp.Slice, Arguments: var sliced })
        return Of(sliced[0]) is (var whole, null, null) && sliced.Skip(1).All(bound => bound.Type == IrType.I32) ? (whole, sliced[1], sliced.Count > 2 ? sliced[2] : null) : null;

      if (view is not IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: { Count: > 0 } arguments } || arguments[0] is not { Type.IsArray: true } array || !IsName(array) && !(elements && IsElement(array)))
        return null;
      if (arguments.Skip(1).Any(bound => bound.Type != IrType.I32))
        return null;

      return (array, arguments.Count > 1 ? arguments[1] : null, arguments.Count > 2 ? arguments[2] : null);
    }

    private static bool IsElement(IrExpr array) => Element(array) is var (rows, _, _) && IsName(rows);

    /// <summary>An element of an array or a list: what holds it, the index and the element made again at another index.</summary>
    private static (IrExpr Rows, IrExpr Index, Func<IrExpr, IrExpr> At)? Element(IrExpr array) => array switch {
      IrArrayLoad load => (load.Array, load.Index, index => load with { Index = index }),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } get => (list, index, other => get with { Arguments = [list, other] }),
      _ => null
    };

    private static bool IsName(IrExpr array) => array switch {
      IrLocalRef or IrGlobalRef => true,
      IrFieldLoad { Target: var target } => IsName(target),
      _ => false
    };

    private IrLocal Temporary(IrType type, string stem) {
      var local = new IrLocal($"pv{stem}{this.Temporaries.Count}", type);
      this.Temporaries.Add(local);
      return local;
    }

    /// <summary>The statements that hold a part's start and length and test them against the array.</summary>
    private Part Bound((IrExpr Array, IrExpr? Start, IrExpr? Length) view, List<IrStmt> statements) {
      var start = this.Temporary(IrType.I32, "start");
      statements.Add(new IrDeclare(start, view.Start is { } given ? this.Expression(given) : new IrConst(IrType.I32, 0)));
      var length = this.Temporary(IrType.I32, "length");
      var all = new IrArrayLength(view.Array);
      statements.Add(new IrDeclare(length, view.Length is { } counted ? this.Expression(counted) : new IrBinary(IrBinaryOp.Subtract, all, new IrLocalRef(start))));
      var outside = Any(
        new IrBinary(IrBinaryOp.Less, new IrLocalRef(start), new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Greater, new IrLocalRef(start), all),
        new IrBinary(IrBinaryOp.Less, new IrLocalRef(length), new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Greater, new IrLocalRef(length), new IrBinary(IrBinaryOp.Subtract, all, new IrLocalRef(start))));
      statements.Add(Throwing(outside));
      return new(view.Array, new IrLocalRef(start), new IrLocalRef(length));
    }

    private static IrExpr Any(params IrExpr[] tests) => tests.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

    private static IrIf Throwing(IrExpr condition) {
      var type = IrExceptionClass.ArgumentOutOfRangeException;
      return new IrIf(condition, new IrBlock([new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []))]), null);
    }

    private static IrExprStmt ArrayCopy(Part from, Part to, IrExpr length)
      => new(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [from.Array, from.Start, to.Array, to.Start, length]));

    private IrBlock Copy((IrExpr, IrExpr?, IrExpr?) source, (IrExpr, IrExpr?, IrExpr?) target) {
      var statements = new List<IrStmt>();
      var from = this.Bound(source, statements);
      var to = this.Bound(target, statements);
      statements.Add(Throwing(new IrBinary(IrBinaryOp.Greater, from.Length, to.Length)));
      statements.Add(ArrayCopy(from, to, from.Length));
      return new IrBlock(statements);
    }

    private IrBlock Fill((IrExpr Array, IrExpr?, IrExpr?) view, IrExpr value) {
      var statements = new List<IrStmt>();
      var part = this.Bound(view, statements);
      var held = this.Temporary(view.Array.Type.Element!, "value");
      statements.Add(new IrDeclare(held, value));
      var index = this.Temporary(IrType.I32, "i");
      statements.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
      statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), part.Length), new IrBlock([
        new IrStore(part.Array, new IrBinary(IrBinaryOp.Add, part.Start, new IrLocalRef(index)), new IrLocalRef(held)),
        new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))])));
      return new IrBlock(statements);
    }

    private IrBlockValue ToArray((IrExpr Array, IrExpr? Start, IrExpr? Length) view, IrType type) {
      var statements = new List<IrStmt>();
      // An element is read again as a name is, at an index computed once.
      if (Element(view.Array) is var (_, index, at) && index is not (IrLocalRef or IrConst)) {
        var held = this.Temporary(index.Type, "index");
        statements.Add(new IrDeclare(held, index));
        view = view with { Array = at(new IrLocalRef(held)) };
      }

      var part = this.Bound(view, statements);
      var made = this.Temporary(type, "array");
      statements.Add(new IrDeclare(made, new IrNewArray(type, part.Length)));
      statements.Add(ArrayCopy(part, new Part(new IrLocalRef(made), new IrConst(IrType.I32, 0), part.Length), part.Length));
      return new IrBlockValue(new IrBlock(statements), new IrLocalRef(made));
    }

  }

}
