using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// The negations and products of floats whose zero nothing tells from the other one (#4284). perl computes two whole numbers as
/// integers, which have one zero, so the sign of theirs has to be put back where something reads it: not a comparison, a magnitude
/// or a conversion to an integer, nor a sum, whose zero perl makes +0 whatever the signs of its operands. A variable shows the sign
/// where something it ends in does; what a call, a field, an element or the caller gets, anything may read.
/// </summary>
internal sealed class PerlZeroSigns {

  /// <summary>What reads a value: a variable, something that does not tell its zeros apart, or anything else.</summary>
  private readonly record struct Reader(IrLocal? Local, bool IsBlind) {

    public static readonly Reader Any = new(null, false);

    public static readonly Reader Blind = new(null, true);

    public static Reader Of(IrLocal local) => new(local, false);

  }

  private readonly List<(IrExpr Node, Reader Reader)> _nodes = [];

  /// <summary>The variables something reads the sign of a zero of.</summary>
  private readonly HashSet<IrLocal> _seen = [];

  /// <summary>The variables each variable is computed from.</summary>
  private readonly Dictionary<IrLocal, HashSet<IrLocal>> _sources = [];

  /// <summary>The negations and products of a body, its closures included, whose zero may have either sign; compared by reference.</summary>
  /// <param name="body">The body of a function.</param>
  public static IEnumerable<IrExpr> Unseen(IrBlock body) {
    var signs = new PerlZeroSigns();
    signs.Block(body);
    signs.Spread();
    // A node that stands in the tree twice is seen where one of its readers sees it.
    return signs._nodes.GroupBy(entry => entry.Node, (IEqualityComparer<IrExpr>)ReferenceEqualityComparer.Instance).Where(node => !node.Any(entry => signs.Sees(entry.Reader))).Select(node => node.Key);
  }

  private bool Sees(Reader reader) => !reader.IsBlind && (reader.Local is not { } local || this._seen.Contains(local));

  private void Spread() {
    var pending = new Queue<IrLocal>(this._seen);
    while (pending.TryDequeue(out var local))
      foreach (var source in this._sources.GetValueOrDefault(local, []))
        if (this._seen.Add(source))
          pending.Enqueue(source);
  }

  private void Block(IrBlock block) {
    foreach (var statement in block.Statements)
      this.Statement(statement);
  }

  private void Statement(IrStmt statement) {
    switch (statement) {
      case IrDeclare { Initializer: { } first } declaration:
        this.Read(first, Reader.Of(declaration.Local));
        break;
      case IrAssign assignment:
        this.Read(assignment.Value, Reader.Of(assignment.Local));
        break;
      case IrExprStmt left:
        this.Read(left.Expression, Reader.Blind);
        break;
      default:
        foreach (var expression in IrTree.Expressions(statement))
          this.Read(expression, Reader.Any);
        foreach (var block in IrTree.Blocks(statement))
          this.Block(block);
        break;
    }
  }

  private void Read(IrExpr expression, Reader reader) {
    switch (expression) {
      case IrLocalRef { Local: var local }:
        this.Note(local, reader);
        break;
      case IrStep { Target: IrLocalRef { Local: var stepped } }:
        this.Note(stepped, reader);
        break;
      case IrBind bind:
        this.Read(bind.Value, Reader.Of(bind.Local));
        this.Note(bind.Local, reader);
        break;
      case IrUnary { Op: IrUnaryOp.Negate, Type.IsFloat: true } or IrBinary { Op: IrBinaryOp.Multiply, Type.IsFloat: true }:
        this._nodes.Add((expression, reader));
        this.Operands(expression, reader);
        break;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual }
        or IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Type.IsFloat: true }
        or IrConvert { Type: { IsInteger: true } or { IsBigInt: true } }
        or IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 or IrIntrinsicOp.Abs or IrIntrinsicOp.IsNaN or IrIntrinsicOp.IsFinite or IrIntrinsicOp.IsInfinity }:
        this.Operands(expression, Reader.Blind);
        break;
      // A zero dividend makes a zero of some sign, a zero divisor an infinity, whose sign everything tells.
      case IrBinary { Op: IrBinaryOp.Divide, Type.IsFloat: true } quotient:
        this.Read(quotient.Left, reader);
        this.Read(quotient.Right, Reader.Any);
        break;
      // The remainder has the sign of its dividend.
      case IrBinary { Op: IrBinaryOp.Remainder, Type.IsFloat: true } remainder:
        this.Read(remainder.Left, reader);
        this.Read(remainder.Right, Reader.Blind);
        break;
      case IrConvert { Type.IsFloat: true, Operand.Type.IsFloat: true }
        or IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.Truncate, Type.IsFloat: true }:
        this.Operands(expression, reader);
        break;
      case IrConditional choice:
        this.Read(choice.Condition, Reader.Any);
        this.Read(choice.WhenTrue, reader);
        this.Read(choice.WhenFalse, reader);
        break;
      case IrBlockValue value:
        this.Block(value.Body);
        this.Read(value.Value, reader);
        break;
      case IrLambda lambda:
        this._seen.UnionWith(lambda.Captures);
        this.Block(lambda.Body);
        break;
      default:
        this.Operands(expression, Reader.Any);
        break;
    }
  }

  private void Operands(IrExpr expression, Reader reader) {
    foreach (var operand in IrTree.Operands(expression))
      this.Read(operand, reader);
  }

  private void Note(IrLocal local, Reader reader) {
    if (reader.IsBlind)
      return;

    if (reader.Local is not { } target)
      this._seen.Add(local);
    else if (this._sources.TryGetValue(target, out var sources))
      sources.Add(local);
    else
      this._sources.Add(target, [local]);
  }

}
