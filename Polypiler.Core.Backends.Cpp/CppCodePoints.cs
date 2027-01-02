using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The loops over the code points of a text in a module whose strings are <c>std::string</c>. Such a string holds a
/// unit in each byte and so no half of a surrogate pair: a code point is one unit, and the loop counts them.
/// </summary>
/// <remarks>
/// The width is one where the loop has just tested that the position is below the length. Anywhere else the operation
/// stays, as it throws outside of the text. A position the rest of the pass does not name is stepped behind the pass,
/// which makes the loop a counted one.
/// </remarks>
internal sealed class CppCodePoints : CppMapper {

  private readonly List<IrExpr> _nodes;
  private readonly List<IrStmt> _statements;
  private readonly HashSet<IrLocal> _dropped = [];

  private CppCodePoints(IrFunction function)
    => (this._nodes, this._statements) = ([.. IrTree.Nodes(function.Body)], [.. CppInPlace.Statements(function.Body)]);

  /// <summary>Whether a module asks for the width of a code point.</summary>
  /// <param name="module">The module.</param>
  public static bool AreMeasured(IrModule module) => module.Functions.Any(IsMeasuring);

  /// <summary>Makes the loops over code points loops over units.</summary>
  /// <param name="module">A module whose strings hold no unit above U+00FF.</param>
  /// <returns>The module rebuilt.</returns>
  public static IrModule Run(IrModule module) => module with {
    Functions = [.. module.Functions.Select(function => IsMeasuring(function) ? function with { Body = new CppCodePoints(function).Block(function.Body) } : function)]
  };

  private static bool IsMeasuring(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrNextCodePoint });

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression);

  protected override IrStmt Statement(IrStmt statement) => base.Statement(this.Counted(statement) ?? statement);

  protected override IrBlock Block(IrBlock block) {
    var rebuilt = base.Block(block);
    return new([.. rebuilt.Statements.Where(statement => statement is not IrDeclare { Local: var local, Initializer: null or IrConst } || !this._dropped.Contains(local))]) { Origins = block.Origins };
  }

  /// <summary>The loop with the width of its code points known, or <see langword="null"/> for any other statement.</summary>
  private IrStmt? Counted(IrStmt loop) {
    var (condition, body, step) = loop switch {
      IrWhile tested => (tested.Condition, tested.Body, null),
      IrFor stepped => (stepped.Condition, stepped.Body, stepped.Step),
      _ => ((IrExpr?)null, null!, null)
    };
    if (condition is not IrBinary {
          Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var at },
          Right: IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrLocalRef { Local: var text }] }
        }
        || body.Statements is not [IrDeclare or IrAssign or IrExprStmt, ..] || this.IsShared(at) || this.IsShared(text))
      return null;

    // What the first statement reads is what the condition has tested, unless it writes one of them in between.
    var first = body.Statements[0];
    var isWidth = new Replaced(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrNextCodePoint, Arguments: [IrLocalRef { Local: var of }, IrLocalRef { Local: var from }] } && of == text && from == at
      ? CppCounters.One(IrType.I32) : null);
    if (IrTree.Nodes(first).Any(node => node is IrStep { Target: IrLocalRef { Local: var moved } } && moved == at))
      return null;

    var known = isWidth.Of(first);
    if (!isWidth.HasReplaced)
      return null;

    List<IrStmt> pass = [known, .. body.Statements.Skip(1)];
    var width = known switch {
      IrDeclare { Initializer: IrConst } declared => declared.Local,
      IrAssign { Value: IrConst } assigned => assigned.Local,
      _ => null
    };
    if (width is not null && this.IsOnlyOf(width, loop)) {
      var one = new Replaced(node => node is IrLocalRef { Local: var read } && read == width ? CppCounters.One(width.Type) : null);
      pass = [.. pass.Skip(1).Select(one.Of)];
      step = step is null ? null : one.Of(step);
      this._dropped.Add(width);
    }

    // A part of one unit is the text of that unit.
    var unit = new Replaced(node => node is IrIntrinsic { Op: IrIntrinsicOp.StrSubstring, Arguments: [var of, var from, IrConst { Value: 1 }] }
      ? new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [of, from])]) : null);
    pass = [.. pass.Select(unit.Of)];
    if (step is not null)
      return new IrFor(condition, new(pass), step);

    var moves = pass.FindIndex(statement => CppCounters.StepOf(statement) is { IsByOne: true, IsUp: true } taken && taken.Counter == at);
    return moves >= 0 && this.IsOnlyOf(at, loop) && !pass.Skip(moves + 1).Any(statement => Names(statement, at)) && !pass.Take(moves).Any(CppCounters.Continues)
      ? new IrFor(condition, new([.. pass.Where((_, index) => index != moves)]), new([pass[moves]]))
      : new IrWhile(condition, new(pass));
  }

  /// <summary>Whether a closure or a reference may write a variable while the loop runs.</summary>
  private bool IsShared(IrLocal local) => this._nodes.Any(node => node is IrLambda or IrRef && IrTree.Nodes(node).Any(inner => inner is IrLocalRef { Local: var named } && named == local));

  /// <summary>Whether a variable is set once in a loop and read nowhere but there, so that no other value of it is ever seen.</summary>
  private bool IsOnlyOf(IrLocal local, IrStmt loop) {
    return !this.IsShared(local) && this._nodes.Count(IsIt) == IrTree.Nodes(loop).Count(IsIt)
      && this._statements.Count(statement => statement is IrAssign assign && assign.Local == local) <= 1;

    bool IsIt(IrExpr node) => node is IrLocalRef { Local: var named } && named == local;
  }

  private static bool Names(IrStmt statement, IrLocal local) => IrTree.Nodes(statement).Any(node => node is IrLocalRef { Local: var named } && named == local) || CppCounters.Writes(statement, local);

  /// <summary>Puts expressions in the place of others.</summary>
  private sealed class Replaced(Func<IrExpr, IrExpr?> by) : CppMapper {

    public bool HasReplaced { get; private set; }

    public IrStmt Of(IrStmt statement) => this.Statement(statement);

    public IrBlock Of(IrBlock block) => this.Block(block);

    protected override IrExpr Value(IrExpr expression) {
      if (by(expression) is not { } other)
        return this.Inside(expression);

      this.HasReplaced = true;
      return other;
    }

  }

}
