using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The <c>f64</c> variables of a function of which something may tell <c>-0</c> from <c>0</c> (#4331). The remainder of a
/// negative number may be <c>-0</c>, which no integer is, <c>positions %= 64</c>. No comparison and no conversion to an
/// integer tells the two apart, and arithmetic hands the sign of a zero on to the sign of a zero at most. So a variable
/// that ends in those alone, itself or through others, may be an integer whatever zero it holds.
/// </summary>
internal sealed class CppZeroSigns {

  private readonly HashSet<IrLocal> _seen = [];

  /// <summary>The variables each variable is computed from.</summary>
  private readonly Dictionary<IrLocal, HashSet<IrLocal>> _sources = [];

  private CppZeroSigns() { }

  /// <summary>Finds the variables of a function whose zero has a sign something may see.</summary>
  /// <param name="body">The body of the function; what its closures read is seen.</param>
  public static IReadOnlySet<IrLocal> Seen(IrBlock body) {
    var signs = new CppZeroSigns();
    signs.Block(body);
    var pending = new Queue<IrLocal>(signs._seen);
    while (pending.TryDequeue(out var local))
      foreach (var source in signs._sources.GetValueOrDefault(local, []))
        if (signs._seen.Add(source))
          pending.Enqueue(source);
    return signs._seen;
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

  /// <summary>What reads a value: a variable, something that does not tell its zeros apart, or anything else.</summary>
  private readonly record struct Reader(IrLocal? Local, bool IsBlind) {

    public static readonly Reader Any = new(null, false);

    public static readonly Reader Blind = new(null, true);

    public static Reader Of(IrLocal local) => new(local, false);

  }

  private void Read(IrExpr expression, Reader reader) {
    switch (expression) {
      case IrLocalRef { Type.Kind: IrTypeKind.F64, Local: var local }:
        this.Note(local, reader);
        break;
      case IrStep { Target: IrLocalRef { Type.Kind: IrTypeKind.F64, Local: var stepped } }:
        this.Note(stepped, reader);
        break;
      case IrBind bind:
        this.Read(bind.Value, Reader.Of(bind.Local));
        this.Note(bind.Local, reader);
        break;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual }
        or IrConvert { Type.IsInteger: true }
        or IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 }:
        this.Operands(expression, Reader.Blind);
        break;
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 }
        or IrUnary { Op: IrUnaryOp.Negate, Type.Kind: IrTypeKind.F64 }
        or IrIntrinsic { Op: IrIntrinsicOp.Floor or IrIntrinsicOp.Truncate, Type.Kind: IrTypeKind.F64 }:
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
        break;
      default:
        // A division by a zero is an infinity of its sign, and a call or a field may hand it to anyone.
        this.Operands(expression, Reader.Any);
        break;
    }
  }

  private void Operands(IrExpr expression, Reader reader) {
    foreach (var operand in IrTree.Operands(expression))
      this.Read(operand, reader);
  }

  private void Note(IrLocal local, Reader reader) {
    if (reader.Local is not { } target) {
      if (!reader.IsBlind)
        this._seen.Add(local);
    } else if (this._sources.TryGetValue(target, out var sources))
      sources.Add(local);
    else
      this._sources.Add(target, [local]);
  }

}
