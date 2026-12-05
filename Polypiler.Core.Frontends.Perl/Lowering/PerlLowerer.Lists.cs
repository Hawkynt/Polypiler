using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>map</c> and <c>grep</c> (#1906, perlfunc): each element of the list in turn is <c>$_</c>, the
/// block or the expression is evaluated, and <c>map</c> gathers its values in list context - none, one
/// or several per element - while <c>grep</c> gathers the elements it is true of. Where the list is one
/// array, <c>$_</c> is its element: a write to <c>$_</c> writes the array. In scalar context the value
/// is the number of values gathered. The loop is the body of a function called where the
/// <c>map</c> stands, so that it is an expression wherever perl evaluates it.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The names of the locals of functions made inside a body, which no later local of the body takes.</summary>
  private readonly HashSet<string> _innerNames = new(StringComparer.Ordinal);

  /// <summary>What a list adds, in order: a value, the elements of a list or an array, a range, or one of two lists.</summary>
  private abstract record ListPiece;

  private sealed record ValuePiece(IrExpr Value) : ListPiece;

  private sealed record SpreadPiece(IrExpr Values) : ListPiece;

  private sealed record RangePiece(IrExpr Start, IrExpr End, IrType Type) : ListPiece;

  private sealed record ChoicePiece(IrExpr Condition, IReadOnlyList<ListPiece> Then, IReadOnlyList<ListPiece> Else) : ListPiece;

  /// <summary>Whether an item of a list is a <c>map</c>, a <c>grep</c> or a <c>sort</c>, whose values perl interpolates into the list.</summary>
  private static bool IsListBlockCall(PerlExpr item) => item is PerlCall { Builtin: true, Name: "map" or "grep" or "sort" };

  /// <summary>A call that gives a list: a map, a grep or a sort, or ntheory's divisors or factor (#1966).</summary>
  private bool IsListCall(PerlExpr item) => IsListBlockCall(item) || item is PerlCall call && this.NumberTheoryFunction(call) is "divisors" or "factor";

  /// <summary>The items of a list, with the lists and word lists in it opened.</summary>
  private static IEnumerable<PerlExpr> Flattened(PerlExpr item) => item switch {
    PerlList list => list.Items.SelectMany(Flattened),
    PerlWords words => ListItems(words),
    _ => [item]
  };

  private IrExpr LowerMapGrep(PerlCall call, PerlWant want) {
    var arguments = call.Arguments ?? [];
    var (head, rest) = call.Block is null ? (arguments[0], arguments.Skip(1)) : (null, arguments);
    PerlNode code = call.Block is { } block ? block : head!;
    if (PerlWalk.Descendants(code, intoSubs: false).Any(node => node is PerlJump { Keyword: "return" }))
      throw this.Fail(PerlFrontend.ControlUnsupported, $"return in the block of {call.Name}");
    var items = rest.SelectMany(Flattened).ToList();

    var outerLocals = this._locals.Count;
    var saved = (this._hoisting, this._topicVar, Loops: this._loops.ToArray());
    this._hoisting = null;
    this._loops.Clear();
    var body = new List<IrStmt>();
    try {
      var aliased = items is [var only] && IsArrayItem(only);
      var source = aliased
        ? (items[0] is PerlDeref { Reference: PerlVariable { Sigil: '$' } reference } ? this.LiftExpr(reference, PerlWant.Scalar) : this.LiftExpr(items[0], PerlWant.List))
        : new IrLocalRef(this.Collected(items.SelectMany(this.SourcePieces).ToList(), body));
      var elemType = source.Type.Element!;
      var list = this.TempLocal(source.Type, "_src");
      var index = this.TempLocal(IrType.I32, "_idx");
      var topic = this.TempLocal(elemType, "_topic");
      body.Add(new IrDeclare(list, source));
      body.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
      var (at, isList) = (new IrLocalRef(index), source.Type.IsList);
      var loop = new List<IrStmt> {
        new IrDeclare(topic, isList ? new IrCollection(IrCollectionOp.ListGet, elemType, [new IrLocalRef(list), at]) : new IrArrayLoad(new IrLocalRef(list), at))
      };
      this._topicVar = topic;
      var value = this.BlockValue(call, head, loop);
      IrLocal result;
      if (call.Name == "grep") {
        var truth = value is null ? new IrConst(IrType.Bool, 0) : this.Hoisting(value, loop, () => this.Truth(this.LiftExpr(value, PerlWant.Scalar)));
        result = this.TempLocal(IrType.List(elemType), "_found");
        loop.Add(new IrIf(truth, new([new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(result), new IrLocalRef(topic)]))]), null));
      } else {
        var pieces = value is null ? [] : this.Hoisting(value, loop, () => this.ValuePieces(value));
        result = this.TempLocal(IrType.List(this.ElementOf(pieces)), "_mapped");
        this.Append(result, pieces, loop);
      }
      if (IsVarWritten(new IrBlock(loop), topic)) {
        if (!aliased && items.Any(item => item is PerlVariable { Sigil: '$' } or PerlElement))
          throw this.Fail(PerlFrontend.ArrayUnsupported, $"a write to $_ in {call.Name} of a list that is not one array");
        if (aliased)
          loop.Add(isList
            ? new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [new IrLocalRef(list), at, new IrLocalRef(topic)]))
            : new IrStore(new IrLocalRef(list), at, new IrLocalRef(topic)));
      }
      var count = isList ? (IrExpr)new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)]) : new IrArrayLength(new IrLocalRef(list));
      body.Add(new IrDeclare(result, new IrCollection(IrCollectionOp.ListNew, result.Type, [])));
      body.Add(new IrFor(new IrBinary(IrBinaryOp.Less, at, count), new(loop),
        new([new IrAssign(index, new IrBinary(IrBinaryOp.Add, at, new IrConst(IrType.I32, 1)))])));
      body.Add(new IrReturn(new IrLocalRef(result)));

      var inner = this._locals.GetRange(outerLocals, this._locals.Count - outerLocals);
      foreach (var local in inner)
        this._innerNames.Add(local.Name);
      var mapped = new IrInvoke(result.Type, IrLambda.Of([], result.Type, inner, new IrBlock(body)), []);
      return want == PerlWant.Scalar ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [mapped]) : mapped;
    } finally {
      this._locals.RemoveRange(outerLocals, this._locals.Count - outerLocals);
      (this._hoisting, this._topicVar) = (saved._hoisting, saved._topicVar);
      this._loops.Clear();
      foreach (var loop in saved.Loops.Reverse())
        this._loops.Push(loop);
    }
  }

  /// <summary>
  /// <c>%h = map { $_ =&gt; 1 } LIST</c> or <c>%h = @a</c> (#1907): the values pair up as keys and values, a key without its value
  /// taking the element type's empty value. A hash that exists is replaced once the pairs are gathered,
  /// its values keeping their type.
  /// </summary>
  private void LowerPairsAssign(PerlVariable hash, IrExpr values, List<IrStmt> statements) {
    var elemType = values.Type.Element!;
    if (values.Type.IsArray)
      values = new IrCollection(IrCollectionOp.ListFromArray, IrType.List(elemType), [values]);
    var existed = this.TryLocal(hash.Lexical!, out var existing);
    var mapType = existed ? existing.Type : IrType.Map(IrType.String, elemType, MapOrder.Insertion);
    var valueType = mapType.Element!;
    IrExpr Value(IrExpr value) => valueType == elemType ? value : elemType.IsVariant ? this.Unboxed(value, valueType) : this.ToType(value, valueType);
    var (list, pairs, at) = (this.TempLocal(values.Type, "_pairs"), this.TempLocal(mapType, "_hash"), this.TempLocal(IrType.I32, "_i"));
    statements.Add(new IrDeclare(list, values));
    statements.Add(new IrDeclare(pairs, new IrCollection(IrCollectionOp.MapNew, mapType, [])));
    statements.Add(new IrDeclare(at, new IrConst(IrType.I32, 0)));
    IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)]);
    IrExpr At(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, elemType, [new IrLocalRef(list), index]);
    var next = new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 1));
    var put = new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [new IrLocalRef(pairs), this.ToStringExpr(At(new IrLocalRef(at))),
      new IrConditional(new IrBinary(IrBinaryOp.Less, next, Count()), Value(At(next)), DefaultExpr(valueType))]));
    statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), Count()),
      new([put, new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 2)))])));
    if (existed)
      statements.Add(new IrAssign(existing, new IrLocalRef(pairs)));
    else
      statements.Add(new IrDeclare(this.DeclareLocal(hash.Name, mapType, hash.Lexical), new IrLocalRef(pairs)));
  }

  /// <summary>
  /// The statements of the block before its last into <paramref name="loop"/>, and the expression whose
  /// value the element gives: the last statement's, the head of the expression form, or none for an
  /// empty block. A block that ends in a statement other than an expression is refused.
  /// </summary>
  private PerlExpr? BlockValue(PerlCall call, PerlExpr? head, List<IrStmt> loop) {
    if (call.Block is null)
      return head;
    var ops = call.Block.Statements.Where(statement => !IsOpless(statement)).ToList();
    if (ops is [])
      return null;
    if (ops[^1] is not PerlExpressionStatement { Modifier: null } last)
      throw this.Fail(PerlFrontend.ControlUnsupported, $"a block of {call.Name} that ends in a statement");
    this.LowerStatements(ops.Take(ops.Count - 1).ToList(), loop, null, PerlWant.Void, allowImplicitReturn: false);
    (this._line, this._integer) = (last.Line, last.Integer);
    return last.Expression;
  }

  /// <summary>The pieces of the list a map or a grep runs over: a range, the elements of an array or of a map, a value.</summary>
  private IEnumerable<ListPiece> SourcePieces(PerlExpr item) {
    if (item is PerlBinary { Operator: ".." } range) {
      var (start, end) = (this.RangeBound(range.Left), this.RangeBound(range.Right));
      var type = start.Type == IrType.I32 && end.Type == IrType.I32 ? IrType.I32 : IrType.I64;
      return [new RangePiece(this.ToType(start, type), this.ToType(end, type), type)];
    }
    return IsArrayItem(item) || this.IsListCall(item)
      ? [new SpreadPiece(this.LiftExpr(item, PerlWant.List))]
      : [new ValuePiece(this.LiftExpr(item, PerlWant.Scalar))];
  }

  /// <summary>An end of a range: an integer, a scalar of any kind as its integer.</summary>
  private IrExpr RangeBound(PerlExpr bound) {
    var value = this.LiftExpr(bound, PerlWant.Scalar);
    if (value.Type.IsVariant)
      return this.Unboxed(value, IrType.I64);
    if (!value.Type.IsInteger)
      throw this.Fail(PerlFrontend.ControlUnsupported, "a range of anything but integers in map or grep");
    return value.Type == IrType.I32 ? value : this.ToSigned64(value);
  }

  /// <summary>The pieces the value of a map's block gives in list context.</summary>
  private List<ListPiece> ValuePieces(PerlExpr value) {
    switch (value) {
      case PerlList list:
        return [.. list.Items.SelectMany(this.ValuePieces)];
      case PerlWords words:
        return [.. ListItems(words).SelectMany(this.ValuePieces)];
      case PerlTernary ternary when this.Fold(ternary.Condition) is { } folded:
        return this.ValuePieces(folded.Truth ? ternary.Then : ternary.Else);
      case PerlTernary ternary:
        return [new ChoicePiece(this.Truth(this.LiftExpr(ternary.Condition, PerlWant.Scalar)), this.ValuePieces(ternary.Then), this.ValuePieces(ternary.Else))];
      default:
        return [.. this.SourcePieces(value)];
    }
  }

  /// <summary>A new list of the pieces, in order, of the type they share.</summary>
  private IrLocal Collected(IReadOnlyList<ListPiece> pieces, List<IrStmt> statements) {
    var list = this.TempLocal(IrType.List(this.ElementOf(pieces)), "_items");
    statements.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])));
    this.Append(list, pieces, statements);
    return list;
  }

  /// <summary>The type the values of the pieces share: the same type, a wider number, or a scalar of any kind.</summary>
  private IrType ElementOf(IEnumerable<ListPiece> pieces) {
    IrExpr? shared = null;
    foreach (var sample in Samples(pieces))
      shared = shared is null ? sample : Sample(this.CommonOrVariant(shared, sample));
    return shared?.Type ?? IrType.I64;
  }

  private static IEnumerable<IrExpr> Samples(IEnumerable<ListPiece> pieces) => pieces.SelectMany(piece => piece switch {
    ValuePiece value => [value.Value],
    SpreadPiece spread => [Sample(spread.Values.Type.Element!)],
    RangePiece range => [Sample(range.Type)],
    _ => Samples(((ChoicePiece)piece).Then).Concat(Samples(((ChoicePiece)piece).Else))
  });

  /// <summary>Adds the values of the pieces to a list, each as the list's element type.</summary>
  private void Append(IrLocal list, IReadOnlyList<ListPiece> pieces, List<IrStmt> statements) {
    var elemType = list.Type.Element!;
    IrStmt Add(IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), this.ToType(value, elemType)]));
    foreach (var piece in pieces) {
      switch (piece) {
        case ValuePiece value:
          statements.Add(Add(value.Value));
          break;
        case SpreadPiece spread:
          var element = this.TempLocal(spread.Values.Type.Element!, "_e");
          var source = spread.Values.Type.IsArray ? new IrCollection(IrCollectionOp.ListFromArray, IrType.List(element.Type), [spread.Values]) : spread.Values;
          statements.Add(new IrForEachCollection(source, EnumerationMode.Live, element, null, new([Add(new IrLocalRef(element))])));
          break;
        case RangePiece range:
          var (end, counter) = (this.TempLocal(range.Type, "_end"), this.TempLocal(range.Type, "_iter"));
          statements.Add(new IrDeclare(counter, range.Start));
          statements.Add(new IrDeclare(end, range.End));
          statements.Add(new IrFor(new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(counter), new IrLocalRef(end)), new([Add(new IrLocalRef(counter))]),
            new([new IrAssign(counter, new IrBinary(IrBinaryOp.Add, new IrLocalRef(counter), new IrConst(range.Type, 1)))])));
          break;
        default:
          var choice = (ChoicePiece)piece;
          var (then, otherwise) = (new List<IrStmt>(), new List<IrStmt>());
          this.Append(list, choice.Then, then);
          this.Append(list, choice.Else, otherwise);
          statements.Add(new IrIf(choice.Condition, new(then), new(otherwise)));
          break;
      }
    }
  }

}
