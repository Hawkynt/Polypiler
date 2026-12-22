using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>a.concat(b, …)</c> of JavaScript Arrays whose length never changes: a new Array of the elements
/// of <c>a</c> and then of each argument, in order (ECMA-262 §23.1.3.1). An argument that is no such
/// Array - a list, a typed array, a single value, which <c>concat</c> appends as an element - is refused
/// by name. The copy is a function of the module per element type, which makes the new array and copies
/// both into it, called once per argument.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The functions that join two arrays, by their element type.</summary>
  private readonly Dictionary<IrType, string> _concats = [];

  /// <summary>The functions that fill an array and yield it, by its type.</summary>
  private readonly Dictionary<IrType, string> _fills = [];

  /// <summary>The call the statement being lowered consists of, whose value is dropped.</summary>
  private Node? _statement;

  /// <summary>The functions that copy a part of a list, by its type.</summary>
  private readonly Dictionary<IrType, string> _slices = [];

  /// <summary>
  /// The function of the module that copies the part of a list from a start to an end into a new list,
  /// each position clamped into the list and a negative one counted from its end, as <c>slice</c> does.
  /// </summary>
  private string ListSlice(IrType type) {
    if (this._slices.TryGetValue(type, out var known))
      return known;

    var name = $"$slice{this._slices.Count}";
    this._slices[type] = name;
    var (list, start, end) = (new IrLocal("l", type), new IrLocal("s", IrType.I32), new IrLocal("e", IrType.I32));
    var (count, copy, at, last) = (new IrLocal("n", IrType.I32), new IrLocal("r", type), new IrLocal("i", IrType.I32), new IrLocal("j", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    // A position below 0 is counted from the end, never below 0; any other is at most the length. The sum of two int32 is taken in int64.
    IrExpr Clamped(IrLocal position) => new IrConditional(new IrBinary(IrBinaryOp.Less, Ref(position), I32(0)),
      new IrConvert(IrType.I32, Str(IrIntrinsicOp.Max, IrType.I64, new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, Ref(count), IrConversion.Wrap), new IrConvert(IrType.I64, Ref(position), IrConversion.Wrap)), new IrConst(IrType.I64, 0)), IrConversion.Wrap),
      Min(Ref(position), Ref(count)));
    this.Callbacks.Add(new IrFunction(name, false, type, [list, start, end], [count, copy, at, last], new IrBlock([
      new IrDeclare(count, ListOp(IrCollectionOp.ListCount, type, Ref(list))),
      new IrDeclare(copy, ListOp(IrCollectionOp.ListNew, type)),
      new IrDeclare(at, Clamped(start)),
      new IrDeclare(last, Clamped(end)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), Ref(last)), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, type, Ref(copy), ListOp(IrCollectionOp.ListGet, type, Ref(list), Ref(at)))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), I32(1)))
      ])),
      new IrReturn(Ref(copy))
    ])));
    return name;
  }

  /// <summary>The function of the module that fills a whole array of a type with a value and yields the array, as <c>fill</c> does.</summary>
  private string Filled(IrType type) {
    if (this._fills.TryGetValue(type, out var known))
      return known;

    var name = $"$fill{this._fills.Count}";
    this._fills[type] = name;
    var (array, value) = (new IrLocal("a", type), new IrLocal("v", type.Element!));
    // A span views numbers only: an array of BigInts or of references is filled element by element (#2428).
    if (!type.Element!.IsNumeric) {
      var at = new IrLocal("i", IrType.I32);
      this.Callbacks.Add(new IrFunction(name, false, type, [array, value], [at], new IrBlock([
        new IrDeclare(at, I32(0)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrArrayLength(new IrLocalRef(array))), new IrBlock([
          new IrStore(new IrLocalRef(array), new IrLocalRef(at), new IrLocalRef(value)),
          new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
        ])),
        new IrReturn(new IrLocalRef(array))
      ])));
      return name;
    }

    this.Callbacks.Add(new IrFunction(name, false, type, [array, value], [], new IrBlock([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(type.Element!), [new IrLocalRef(array)]), new IrLocalRef(value)])),
      new IrReturn(new IrLocalRef(array))
    ])));
    return name;
  }

  /// <summary>A call of <c>concat</c> on an Array or a list; <see langword="null"/> for any other call.</summary>
  private IrExpr? Concatenated(CallExpression call) {
    if (call.Callee is not MemberExpression { Computed: false, Property: Identifier { Name: "concat" } } member
        || types.Of(member.Object) is not { Kind: JsKind.Array, IsPlain: true, IsView: false } receiver)
      return null;

    var joinedType = types.Of(call).Ir;
    if (joinedType is not { IsArray: true } and not { Kind: IrTypeKind.List })
      throw this.Unsupported(call, $"concat of {types.Of(member.Object).Describe()} with {string.Join(" and ", call.Arguments.Select(argument => types.Of(argument).Describe()))}");

    // A list among them is joined through a new list, which becomes the Array or the list the place takes (#2410).
    if (receiver.IsGrowable || joinedType.Kind == IrTypeKind.List || call.Arguments.Any(argument => types.Of(argument).IsGrowable))
      return this.ConcatenatedList(call, member, joinedType);

    var type = joinedType;

    var joined = this.Value(member.Object, type);
    foreach (var argument in call.Arguments)
      joined = new IrCall(this.Concat(type), type, [joined, this.Value(argument, type)]);

    return joined;
  }

  /// <summary>The functions that append the elements of a part to a list, by the list's type and the part's.</summary>
  private readonly Dictionary<(IrType List, IrType Part), string> _listAppends = [];

  /// <summary>
  /// <c>a.concat(b, …)</c> where a list takes part (#2410): a new list that each part - a list or an Array -
  /// is appended to, left to right, an element of another number type converted as the element is; the
  /// list is the result or is copied into the Array it is. A part of records of another class, or of no
  /// list or Array, is refused by name.
  /// </summary>
  private IrExpr ConcatenatedList(CallExpression call, MemberExpression member, IrType joinedType) {
    var list = IrType.List(joinedType.Element!);
    IrExpr Append(IrExpr joined, Node node) {
      var part = this.Expression(node);
      if (part.Type is not ({ Kind: IrTypeKind.List } or { IsArray: true }) || (part.Type.Element != list.Element && !(part.Type.Element!.IsNumeric && list.Element!.IsNumeric)))
        throw this.Unsupported(node, $"concat of {JsType.Spell(part.Type)} where {JsType.Spell(list)} is joined");

      return new IrCall(this.ListAppend(list, part.Type), list, [joined, part]);
    }

    var joined = call.Arguments.Aggregate(Append(ListOp(IrCollectionOp.ListNew, list), member.Object), Append);
    return joinedType == list ? joined : ListOp(IrCollectionOp.ListCopyToArray, list, joined);
  }

  /// <summary>The function of the module that appends the elements of a list or an Array to a list and returns the list, each converted to the list's element.</summary>
  private string ListAppend(IrType list, IrType part) {
    if (this._listAppends.TryGetValue((list, part), out var known))
      return known;

    var name = $"$appendlist{this._listAppends.Count}";
    this._listAppends[(list, part)] = name;
    var (joined, source, at) = (new IrLocal("r", list), new IrLocal("p", part), new IrLocal("i", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    var (count, element) = part.Kind == IrTypeKind.List
      ? (ListOp(IrCollectionOp.ListCount, part, Ref(source)), ListOp(IrCollectionOp.ListGet, part, Ref(source), Ref(at)))
      : ((IrExpr)new IrArrayLength(Ref(source)), (IrExpr)new IrArrayLoad(Ref(source), Ref(at)));
    this.Callbacks.Add(new IrFunction(name, false, list, [joined, source], [at], new IrBlock([
      new IrDeclare(at, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), count), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, Ref(joined), Convert(element, list.Element!))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), I32(1)))
      ])),
      new IrReturn(Ref(joined))
    ])));
    return name;
  }

  /// <summary>The function of the module that joins two arrays of a type: <c>r = new T[a.length + b.length]</c>, both copied into it.</summary>
  private string Concat(IrType type) {
    if (this._concats.TryGetValue(type, out var known))
      return known;

    var name = $"$concat{this._concats.Count}";
    this._concats[type] = name;
    var (first, second, joined) = (new IrLocal("a", type), new IrLocal("b", type), new IrLocal("r", type));
    IrExpr View(IrExpr array) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(type.Element!), [array]);
    var length = new IrArrayLength(new IrLocalRef(first));
    // Only numbers have views, and an array of strings or objects is made of its elements: those of any other array - BigInts,
    // strings, objects (#2528) - are added to a new list one by one, which becomes the array.
    if (!type.Element!.IsNumeric) {
      var (list, at) = (IrType.List(type.Element), new IrLocal("i", IrType.I32));
      var collected = new IrLocal("l", list);
      IrExpr Ref(IrLocal local) => new IrLocalRef(local);
      IrStmt Append(IrLocal from) => new IrBlock([
        new IrAssign(at, I32(0)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), new IrArrayLength(Ref(from))), new IrBlock([
          new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, Ref(collected), new IrArrayLoad(Ref(from), Ref(at)))),
          new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), I32(1)))
        ]))
      ]);
      this.Callbacks.Add(new IrFunction(name, false, type, [first, second], [collected, at], new IrBlock([
        new IrDeclare(collected, ListOp(IrCollectionOp.ListNew, list)),
        new IrDeclare(at, I32(0)),
        Append(first),
        Append(second),
        new IrReturn(ListOp(IrCollectionOp.ListCopyToArray, list, Ref(collected)))
      ])));
      return name;
    }

    this.Callbacks.Add(new IrFunction(name, false, type, [first, second], [joined], new IrBlock([
      new IrDeclare(joined, new IrNewArray(type, new IrBinary(IrBinaryOp.Add, length, new IrArrayLength(new IrLocalRef(second))))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(first)), View(new IrLocalRef(joined))])),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [View(new IrLocalRef(second)), new IrIntrinsic(IrIntrinsicOp.Slice, IrType.Span(type.Element!), [View(new IrLocalRef(joined)), length])])),
      new IrReturn(new IrLocalRef(joined))
    ])));
    return name;
  }

}
