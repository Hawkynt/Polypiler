using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The <c>f64</c> variables of a function of which something may tell <c>-0</c> from <c>0</c> (#4331). The remainder of a
/// negative number may be <c>-0</c>, which no integer is, <c>positions %= 64</c>. No comparison and no conversion to an
/// integer tells the two apart, and arithmetic hands the sign of a zero on to the sign of a zero at most. So a variable
/// that ends in those alone, itself or through others, may be an integer whatever zero it holds. So may the result of a
/// function every call of which ends in them (#4458).
/// </summary>
internal sealed class CppZeroSigns {

  /// <summary>What may hold a zero: a variable of the function, or the result of a function by its name.</summary>
  private readonly record struct Place(IrLocal? Local, string? Function);

  /// <summary>The place of what the function itself returns.</summary>
  private static readonly Place _own = new(null, null);

  private readonly HashSet<Place> _seen = [];

  /// <summary>The variables and results each place is computed from.</summary>
  private readonly Dictionary<Place, HashSet<Place>> _sources = [];

  /// <summary>The functions that give a number back, or throw where it has a fraction.</summary>
  private readonly IReadOnlySet<string> _tests;

  private CppZeroSigns(IReadOnlySet<string> tests) => this._tests = tests;

  /// <summary>Reads a function once.</summary>
  /// <param name="body">The body of the function; what its closures read is seen.</param>
  /// <param name="tests">The functions that give a number back, or throw where it has a fraction; <see langword="null"/> for none.</param>
  public static CppZeroSigns Of(IrBlock body, IReadOnlySet<string>? tests = null) {
    var signs = new CppZeroSigns(tests ?? new HashSet<string>());
    signs.Block(body);
    return signs;
  }

  /// <summary>The variables of the function whose zero has a sign something may see.</summary>
  /// <param name="isReturned">Whether something may see that of its result.</param>
  public IReadOnlySet<IrLocal> Seen(bool isReturned) => this.Places(isReturned).Select(place => place.Local).OfType<IrLocal>().ToHashSet();

  /// <summary>The functions whose result shows the sign of its zero to something that calls them by name.</summary>
  /// <param name="functions">The functions of a module, each with whether something the module does not call it by gets its result.</param>
  public static IReadOnlySet<string> Results(IReadOnlyCollection<(string Name, CppZeroSigns Signs, bool IsShown)> functions) {
    var seen = new HashSet<string>(StringComparer.Ordinal);
    int before;
    do {
      before = seen.Count;
      foreach (var (name, signs, isShown) in functions)
        seen.UnionWith(signs.Places(isShown || seen.Contains(name)).Select(place => place.Function).OfType<string>());
    } while (seen.Count > before);

    return seen;
  }

  private HashSet<Place> Places(bool isReturned) {
    var seen = this._seen.ToHashSet();
    if (isReturned)
      seen.Add(_own);
    var pending = new Queue<Place>(seen);
    while (pending.TryDequeue(out var place))
      foreach (var source in this._sources.GetValueOrDefault(place, []))
        if (seen.Add(source))
          pending.Enqueue(source);
    return seen;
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
      case IrReturn { Value: { } value }:
        this.Read(value, new(_own, false));
        break;
      default:
        foreach (var expression in IrTree.Expressions(statement))
          this.Read(expression, Reader.Any);
        foreach (var block in IrTree.Blocks(statement))
          this.Block(block);
        break;
    }
  }

  /// <summary>What reads a value: a variable or the result, something that does not tell its zeros apart, or anything else.</summary>
  private readonly record struct Reader(Place? Place, bool IsBlind) {

    public static readonly Reader Any = new(null, false);

    public static readonly Reader Blind = new(null, true);

    public static Reader Of(IrLocal local) => new(new Place(local, null), false);

  }

  private void Read(IrExpr expression, Reader reader) {
    switch (expression) {
      case IrLocalRef { Type.Kind: IrTypeKind.F64, Local: var local }:
        this.Note(new(local, null), reader);
        break;
      case IrStep { Target: IrLocalRef { Type.Kind: IrTypeKind.F64, Local: var stepped } }:
        this.Note(new(stepped, null), reader);
        break;
      case IrBind bind:
        this.Read(bind.Value, Reader.Of(bind.Local));
        this.Note(new(bind.Local, null), reader);
        break;
      case IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual }
        or IrConvert { Type: { IsInteger: true } or { IsBigInt: true } }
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
        this._seen.UnionWith(lambda.Captures.Select(captured => new Place(captured, null)));
        break;
      case IrCall { Type.Kind: IrTypeKind.F64 } test when this._tests.Contains(test.Function):
        this.Operands(test, reader);
        break;
      case IrCall { Type.Kind: IrTypeKind.F64 } call:
        this.Note(new(null, call.Function), reader);
        this.Operands(call, Reader.Any);
        break;
      case IrMethodCall { Type.Kind: IrTypeKind.F64, Kind: IrMethodCallKind.Direct } call:
        this.Note(new(null, call.Method.Function), reader);
        this.Operands(call, Reader.Any);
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

  private void Note(Place place, Reader reader) {
    if (reader.Place is not { } target) {
      if (!reader.IsBlind)
        this._seen.Add(place);
    } else if (this._sources.TryGetValue(target, out var sources))
      sources.Add(place);
    else
      this._sources.Add(target, [place]);
  }

}
