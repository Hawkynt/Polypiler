using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// The views PowerBASIC writes: a view that one operation takes as soon as it is made, of an array a local,
/// a field or a global names, or a slice of such a view. A copy between two such views is <c>ArrayCopy</c> after the length test of
/// <c>CopyTo</c>, a fill a loop over the part, and a view made into an array a new array the part is copied
/// into. Each part is tested as <c>AsSpan</c> tests it - a start or a length outside the array throws an
/// argument out of range - before anything is read. An array that a later part of the operation may replace
/// under its name is held first, so that the view keeps it. Any other view stays and is refused by name.
/// </summary>
public static class PowerBasicViews {

  /// <summary>The module with its views of arrays written as copies and loops; the same module when it holds none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var changed = false;
    var replaced = module.Functions.SelectMany(function => IrBodies.Statements(function.Body)).OfType<IrGlobalAssign>().Select(assign => assign.Global).ToHashSet();
    var functions = module.Functions.Select(function => {
      var rewriting = new Rewriting(replaced, function.Parameters.Concat(function.Locals).Select(local => local.Name));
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

  /// <summary>A view as the module writes it: a name's array and the bounds of each cut of it, the first one's first.</summary>
  private sealed record Taken(IrExpr Array, IReadOnlyList<(IrExpr Start, IrExpr? Length)> Cuts) {

    public IEnumerable<IrExpr> Bounds => this.Cuts.SelectMany(cut => cut.Length is { } length ? (IrExpr[])[cut.Start, length] : [cut.Start]);

  }

  private sealed class Rewriting(HashSet<IrGlobal> replaced, IEnumerable<string> names) {

    /// <summary>The names of the function's variables, which PowerBASIC tells apart without case.</summary>
    private readonly HashSet<string> _names = new(names, StringComparer.OrdinalIgnoreCase);

    public List<IrLocal> Temporaries { get; } = [];

    public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewCopy, Arguments: [var source, var target] } } when Of(source) is { } from && Of(target) is { } to:
          return this.Copy(from, to);
        case IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ViewFill, Arguments: [var view, var value] } } when Of(view) is { } filled:
          return this.Fill(filled, value);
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
    /// The view an operation takes, when it is one of an array with a name or a slice of one, with bounds that are 32-bit
    /// integers - or, with <paramref name="elements"/>, one of an element of an array or a list such a name holds.
    /// </summary>
    private static Taken? Of(IrExpr view, bool elements = false) {
      if (view is not IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: { Count: > 0 } arguments } made || arguments.Skip(1).Any(bound => bound.Type != IrType.I32))
        return null;

      var whole = made.Op == IrIntrinsicOp.Slice ? Of(arguments[0], elements)
        : arguments[0].Type.IsArray && (IsName(arguments[0]) || elements && IsElement(arguments[0])) ? new Taken(arguments[0], []) : null;
      return whole is null || arguments.Count == 1 ? whole : whole with { Cuts = [.. whole.Cuts, (arguments[1], arguments.Count > 2 ? arguments[2] : null)] };
    }

    /// <summary>Whether an array is an element of an array or a list a name holds: <c>rows[i]</c>.</summary>
    private static bool IsElement(IrExpr array) => array switch {
      IrArrayLoad load => IsName(load.Array),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } => IsName(list),
      _ => false
    };

    private static bool IsName(IrExpr array) => array switch {
      IrLocalRef or IrGlobalRef => true,
      IrFieldLoad { Target: var target } => IsName(target),
      _ => false
    };

    /// <summary>
    /// Whether evaluating an expression may give a name another array: a call may do so to a field or to
    /// a global the module assigns, a statement inside the expression or a reference passed on to a variable too.
    /// </summary>
    private bool MayReplace(IrExpr name, IrExpr expression) => (name is not IrGlobalRef global || replaced.Contains(global.Global)) && IrTree.Nodes(expression).Any(node => node switch {
      IrFieldLoad or IrGlobalRef or IrNewArray => false,
      IrCall or IrMethodCall or IrNew => name is not IrLocalRef,
      _ => !IrPurity.IsSideEffectFreeNode(node)
    });

    private IrLocal Temporary(IrType type, string stem) {
      var name = $"pv{stem}{this.Temporaries.Count}";
      while (!this._names.Add(name))
        name += "_";

      var local = new IrLocal(name, type);
      this.Temporaries.Add(local);
      return local;
    }

    /// <summary>
    /// The statements that hold the start and the length of a view's part and test each cut against what it is
    /// cut from; the array itself is held first where what the operation evaluates after it may replace it, and an element
    /// always, so that its index is computed once.
    /// </summary>
    private Part Bound(Taken view, List<IrStmt> statements, params IEnumerable<IrExpr> later) {
      var array = view.Array;
      if (IsElement(array) || view.Bounds.Concat(later).Any(expression => MayReplace(array, expression))) {
        var held = this.Temporary(array.Type, "held");
        statements.Add(new IrDeclare(held, array));
        array = new IrLocalRef(held);
      }

      // The length is read now: a missing array traps before anything else of the operation runs.
      var length = this.Temporary(IrType.I32, "length");
      statements.Add(new IrDeclare(length, new IrArrayLength(array)));
      var part = new Part(array, new IrConst(IrType.I32, 0), new IrLocalRef(length));
      foreach (var cut in view.Cuts)
        part = this.Cut(part, cut.Start, cut.Length, statements);
      return part;
    }

    /// <summary>A part of a part, held and tested as <c>AsSpan</c> and <c>Slice</c> test it.</summary>
    private Part Cut(Part whole, IrExpr from, IrExpr? count, List<IrStmt> statements) {
      var start = new IrLocalRef(this.Temporary(IrType.I32, "start"));
      statements.Add(new IrDeclare(start.Local, this.Expression(from)));
      var rest = new IrBinary(IrBinaryOp.Subtract, whole.Length, start);
      var length = new IrLocalRef(this.Temporary(IrType.I32, "length"));
      statements.Add(new IrDeclare(length.Local, count is null ? rest : this.Expression(count)));
      var outside = Any(
        new IrBinary(IrBinaryOp.Less, start, new IrConst(IrType.I32, 0)),
        new IrBinary(IrBinaryOp.Greater, start, whole.Length));
      if (count is not null)
        outside = Any(outside, new IrBinary(IrBinaryOp.Less, length, new IrConst(IrType.I32, 0)), new IrBinary(IrBinaryOp.Greater, length, rest));
      statements.Add(Throwing(outside));
      if (whole.Start is IrConst { Value: 0 })
        return new(whole.Array, start, length);

      // The start counts from the start of the array, once it is known to lie in the part.
      statements.Add(new IrAssign(start.Local, new IrBinary(IrBinaryOp.Add, whole.Start, start)));
      return new(whole.Array, start, length);
    }

    private static IrExpr Any(params IrExpr[] tests) => tests.Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

    private static IrIf Throwing(IrExpr condition) {
      var type = IrExceptionClass.ArgumentOutOfRangeException;
      return new IrIf(condition, new IrBlock([new IrThrow(new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []))]), null);
    }

    private static IrExprStmt ArrayCopy(Part from, Part to, IrExpr length)
      => new(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [from.Array, from.Start, to.Array, to.Start, length]));

    private IrBlock Copy(Taken source, Taken target) {
      var statements = new List<IrStmt>();
      var from = this.Bound(source, statements, target.Bounds);
      var to = this.Bound(target, statements);
      statements.Add(Throwing(new IrBinary(IrBinaryOp.Greater, from.Length, to.Length)));
      statements.Add(ArrayCopy(from, to, from.Length));
      return new IrBlock(statements);
    }

    private IrBlock Fill(Taken view, IrExpr value) {
      var statements = new List<IrStmt>();
      var part = this.Bound(view, statements, value);
      var held = this.Temporary(view.Array.Type.Element!, "value");
      statements.Add(new IrDeclare(held, this.Expression(value)));
      var index = this.Temporary(IrType.I32, "i");
      statements.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
      statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), part.Length), new IrBlock([
        new IrStore(part.Array, new IrBinary(IrBinaryOp.Add, part.Start, new IrLocalRef(index)), new IrLocalRef(held)),
        new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))])));
      return new IrBlock(statements);
    }

    private IrBlockValue ToArray(Taken view, IrType type) {
      var statements = new List<IrStmt>();
      var part = this.Bound(view, statements);
      var made = this.Temporary(type, "array");
      statements.Add(new IrDeclare(made, new IrNewArray(type, part.Length)));
      statements.Add(ArrayCopy(part, new Part(new IrLocalRef(made), new IrConst(IrType.I32, 0), part.Length), part.Length));
      return new IrBlockValue(new IrBlock(statements), new IrLocalRef(made));
    }

  }

}
