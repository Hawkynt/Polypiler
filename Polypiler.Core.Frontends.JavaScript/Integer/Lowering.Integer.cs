using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>The <c>DataView</c>s of the function by their variable: the array of bytes each one views, held in a local of its own.</summary>
  private readonly Dictionary<Variable, IrExpr> _views = [];

  /// <summary>
  /// A call that <see cref="JavaScriptIntegerApi"/> maps to an integer operation: <c>Math.abs</c>,
  /// <c>Math.min</c>, <c>Math.max</c> and <c>Math.sign</c> of proven integers, <c>BigInt.asUintN</c> and
  /// <c>BigInt.asIntN</c>, and the methods of a <c>DataView</c>. <see langword="null"/> for any other
  /// call, which is lowered as before.
  /// </summary>
  private IrExpr? IntegerCall(CallExpression call, string? builtin) {
    var arguments = call.Arguments;
    switch (builtin) {
      case "Math.abs" or "Math.sign" or "Math.min" or "Math.max" when types.Of(call).IsInteger:
        var values = arguments.Select(argument => this.Evaluate(argument)).ToList();
        if (builtin == "Math.sign")
          return new IrIntrinsic(IrIntrinsicOp.Sign, IrType.I32, [values[0].Expr]);

        var type = types.Of(call).Ir!;
        if (builtin == "Math.abs")
          return Convert(new IrIntrinsic(IrIntrinsicOp.AbsWrap, values[0].Expr.Type, [values[0].Expr]), type);

        var op = builtin == "Math.min" ? IrIntrinsicOp.Min : IrIntrinsicOp.Max;
        return values.Select(value => Convert(value.Expr, type)).Aggregate((first, second) => new IrIntrinsic(op, type, [first, second]));
      case "BigInt.asUintN" or "BigInt.asIntN":
        if (arguments.Count != 2)
          throw this.Unsupported(call, $"{builtin} with {arguments.Count} arguments");

        if (arguments[0] is not NumericLiteral { Value: >= 1 and <= 64 and var width } || width != System.Math.Floor(width))
          throw this.Unsupported(call, $"{builtin} with a width other than a literal from 1 to 64");

        var unsigned = builtin == "BigInt.asUintN";
        var big = unsigned ? this.Big(arguments[1], Coercion.Uint64, IrType.U64) : this.Big(arguments[1], Coercion.Int64, IrType.I64);
        return width == 64 ? big : new IrIntrinsic(unsigned ? IrIntrinsicOp.ZeroExtend : IrIntrinsicOp.SignExtend, big.Type, [big, new IrConst(IrType.I32, (long)width)]);
      case null when this.ViewOf(call) is var (method, bytes) && bytes is not null:
        return (IrExpr)this.ViewCall(call, method, bytes, false);
      default:
        return null;
    }
  }

  /// <summary>The method a call names and the bytes of the <c>DataView</c> it is called on, or no bytes for a call on anything else.</summary>
  private (string Method, IrExpr? Bytes) ViewOf(CallExpression call)
    => call.Callee is MemberExpression { Computed: false, Object: Identifier view, Property: Identifier { Name: var method } }
      && this._model.Bindings.GetValueOrDefault(view) is Variable variable && this._views.TryGetValue(variable, out var bytes)
        ? (method, bytes) : ("", null);

  /// <summary>
  /// A call of <c>setInt8</c> or <c>setUint8</c> of a <c>DataView</c> that stands as a statement: the
  /// store of the byte into the array. <see langword="null"/> for any other call.
  /// </summary>
  private IrStmt? ByteStore(CallExpression call)
    => this.ViewOf(call) is var (method, bytes) && bytes is not null && method is "setInt8" or "setUint8" ? (IrStmt)this.ViewCall(call, method, bytes, true) : null;

  /// <summary>
  /// A method of a <c>DataView</c>: a read or a write of 8 bits is an element of the array, one of 16,
  /// 32 or 64 bits the endian load or store in the byte order the last argument states as a literal.
  /// A floating-point number is loaded and stored as its binary32 or binary64 encoding; the number
  /// <c>setFloat32</c> stores is rounded to binary32 first.
  /// </summary>
  private object ViewCall(CallExpression call, string method, IrExpr bytes, bool statement) {
    var arguments = call.Arguments;
    if (JavaScriptIntegerApi.ViewType(method) is not { } type)
      throw this.Unsupported(call, $"the DataView method {method}");

    var reads = method.StartsWith("get", System.StringComparison.Ordinal);
    var count = reads ? 1 : 2;
    if (arguments.Count < count || arguments.Count > count + 1)
      throw this.Unsupported(call, $"DataView.{method} with {arguments.Count} arguments");

    var little = arguments.Count > count && type.Size > 1
      ? arguments[count] is BooleanLiteral { Value: var order } ? order : throw this.Unsupported(arguments[count], $"DataView.{method} with a byte order that is not a literal")
      : false;
    var position = this.Present(this.Evaluate(arguments[0]), arguments[0]);
    if (!position.Type.IsWord && position.Type.Kind != JsKind.Number)
      throw this.Unsupported(arguments[0], $"a DataView index that is no number, which is {position.Type.Describe()}");

    // ToIndex drops the fraction and takes NaN as 0, which the saturating conversion does; what is still outside throws (#2530).
    var index = position.Type.IsWord ? Convert(position.Expr, IrType.I32) : new IrConvert(IrType.I32, this.Float(position, arguments[0]), IrConversion.Saturate);
    if (reads && type.Size == 1)
      return Convert(new IrArrayLoad(bytes, index), type);

    if (reads)
      return new IrIntrinsic(little ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig, type, [bytes, index]);

    if (type.Size == 1 && !statement)
      throw this.Unsupported(call, $"DataView.{method} inside an expression");

    var value = type.IsFloat ? Convert(this.Float(arguments[1]), type)
      : type.IsLong ? this.Big(arguments[1], type.IsSigned ? Coercion.Int64 : Coercion.Uint64, type)
      : Convert(type.IsSigned ? this.Int32(arguments[1]) : this.Uint32(arguments[1]), type);
    return type.Size == 1
      ? new IrStore(bytes, index, Convert(value, IrType.U8))
      : new IrIntrinsic(little ? IrIntrinsicOp.StoreLittle : IrIntrinsicOp.StoreBig, IrType.Void, [bytes, index, value]);
  }

  /// <summary>The <c>new ArrayBuffer(n)</c> of a <c>const</c> that only <c>new DataView</c> reads (#2530): an array of n bytes.</summary>
  private readonly HashSet<NewExpression> _viewedBuffers = new(ReferenceEqualityComparer.Instance);

  /// <summary>The variables that hold such a buffer, with the length it is made of.</summary>
  private readonly Dictionary<Variable, Node?> _buffers = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Whether a <c>const</c> declared as <c>new ArrayBuffer(n)</c> is read nowhere but as the one argument of <c>new DataView</c>
  /// or of a typed array, also not by a nested function (#2530, #2926): then it is the bytes, and the views of it read and write
  /// them. Any other read - an element, which an ArrayBuffer does not have, a typed array over a part of it - is refused.
  /// </summary>
  private bool ViewedBuffer(Identifier id, Node? init, Variable variable) {
    if (init is not NewExpression { Callee: Identifier { Name: "ArrayBuffer" } constructor } creation || this._model.Bindings.ContainsKey(constructor) || !variable.IsConstant)
      return false;

    var (named, viewed) = (0, 0);
    void Count(Node node) {
      if (node is NewExpression { Callee: Identifier { Name: var made }, Arguments: [Identifier { Name: var argument }] } && argument == id.Name
          && (made == "DataView" || TypeInference.TypedArrays.ContainsKey(made)))
        ++viewed;
      else if (node is Identifier { Name: var name } && name == id.Name && node != id)
        ++named;

      foreach (var child in node.ChildNodes)
        if (!(child is Identifier && node is MemberExpression { Computed: false } member && member.Property == child))
          Count(child);
    }

    Count((Node)this._model.Candidate.Function.Body);
    if (named != viewed)
      return false;

    this._viewedBuffers.Add(creation);
    this._buffers[variable] = creation.Arguments.FirstOrDefault();
    return true;
  }

  /// <summary>
  /// A <c>const</c> declared as <c>new DataView(bytes.buffer)</c> or <c>new DataView(bytes.buffer,
  /// bytes.byteOffset, bytes.byteLength)</c> of a <c>Uint8Array</c>: no variable of the IR, but the
  /// array, held as it is at this point, which every method of the view works on.
  /// </summary>
  private bool View(VariableDeclarator declarator, Variable variable, List<IrStmt> into) {
    if (declarator.Init is not NewExpression { Callee: Identifier { Name: "DataView" } constructor } creation || this._model.Bindings.ContainsKey(constructor))
      return false;

    var array = creation.Arguments switch {
      [MemberExpression { Computed: false, Object: Identifier bytes, Property: Identifier { Name: "buffer" } }] => bytes,
      [Identifier buffer] when this._model.Bindings.GetValueOrDefault(buffer) is Variable { Local: not null } owner && this._buffers.ContainsKey(owner) => buffer,
      [MemberExpression { Computed: false, Object: Identifier bytes, Property: Identifier { Name: "buffer" } },
        MemberExpression { Computed: false, Object: Identifier offset, Property: Identifier { Name: "byteOffset" } },
        MemberExpression { Computed: false, Object: Identifier length, Property: Identifier { Name: "byteLength" } }]
        when offset.Name == bytes.Name && length.Name == bytes.Name => bytes,
      _ => null
    };
    if (array is null || !variable.IsConstant)
      throw this.Unsupported(creation, variable.IsConstant ? "a DataView that is not made of the buffer of a Uint8Array of the function" : "a DataView in a variable that is not const");

    var value = Spanned(this.Expression(array));
    // A view of bytes is one only with its offset and length: the buffer alone is the whole of the array it views.
    if (value.Type != IrType.Array(IrType.U8) && !(value.Type == IrType.Span(IrType.U8) && creation.Arguments.Count == 3))
      throw this.Unsupported(array, $"a DataView of {value.Type}, which is no Uint8Array");

    var held = new IrLocal($"{variable.Name}$bytes", value.Type);
    this._locals.Add(held);
    into.Add(new IrDeclare(held, value));
    this._views[variable] = new IrLocalRef(held);
    return true;
  }

  /// <summary>
  /// The typed arrays of the function over a buffer of its own that are no <c>Uint8Array</c> (#2926), by their variable: the bytes
  /// of the buffer and the type of an element, which a read loads and a write stores in little-endian order.
  /// </summary>
  private readonly Dictionary<Variable, (IrExpr Bytes, IrType Element)> _typedViews = [];

  /// <summary>
  /// The bytes of the buffer of the function a <c>new</c> of a typed array is made over and the type of its elements (#2926), or
  /// <see langword="null"/> for any other expression.
  /// </summary>
  private (IrExpr Bytes, IrType Element)? BufferView(Node? node) {
    if (node is not NewExpression { Callee: Identifier { Name: var name } constructor, Arguments: [Identifier buffer] } || this._model.Bindings.ContainsKey(constructor)
        || !TypeInference.TypedArrays.TryGetValue(name, out var element) || this._model.Bindings.GetValueOrDefault(buffer) is not Variable { Local: { } bytes } owner
        || !this._buffers.TryGetValue(owner, out var length))
      return null;

    if (length is NumericLiteral { Value: var count } && count % element.Size != 0)
      throw this.Unsupported(node, $"a {name} over an ArrayBuffer of {count} bytes, no multiple of its {element.Size}, which throws a RangeError");

    return (new IrLocalRef(bytes), element);
  }

  /// <summary>Whether the length of the buffer a <see cref="BufferView"/> is made over is a literal, which its lowering has checked.</summary>
  private bool KnownLength(NewExpression view) => this._buffers[(Variable)this._model.Bindings[(Identifier)view.Arguments[0]]] is NumericLiteral;

  /// <summary>
  /// The typed array, other than a <c>Uint8Array</c>, over a buffer of the function that the elements of an expression are read
  /// and written through (#2926): a <c>const</c> declared so, or a <c>new</c> of one; <see langword="null"/> for anything else.
  /// </summary>
  private (IrExpr Bytes, IrType Element)? ElementsOver(Node node) {
    if (node is Identifier view && this._model.Bindings.GetValueOrDefault(view) is Variable variable && this._typedViews.TryGetValue(variable, out var held))
      return held;

    if (this.BufferView(node) is not { } made || made.Element == IrType.U8)
      return null;

    var creation = (NewExpression)node;
    if (made.Element.Size > 1 && !this.KnownLength(creation))
      throw this.Unsupported(node, $"a {((Identifier)creation.Callee).Name} read at once over an ArrayBuffer of a length that is no literal");

    return made;
  }

  /// <summary>
  /// Whether an expression is a <c>Uint8Array</c> over a buffer of the function (#2926), which is the bytes themselves: two of
  /// them are two objects in JavaScript and one array here, so their identity is not kept.
  /// </summary>
  private bool IsBytesOver(Node node)
    => node is Identifier id && this._model.Bindings.GetValueOrDefault(id) is Variable variable && this._byteViews.Contains(variable) || this.BufferView(node) is not null;

  /// <summary>The variables declared as a <c>Uint8Array</c> over a buffer of the function.</summary>
  private readonly HashSet<Variable> _byteViews = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// A <c>const</c> declared as a typed array over a buffer of the function (#2926). A <c>Uint8Array</c> is the bytes themselves
  /// and declared as any array is; any other is no variable of the IR, and its elements are the loads and stores of the bytes.
  /// </summary>
  private bool TypedView(VariableDeclarator declarator, Variable variable, List<IrStmt> into) {
    if (this.BufferView(declarator.Init) is not { } view)
      return false;

    if (view.Element == IrType.U8) {
      this._byteViews.Add(variable);
      return false;
    }

    if (!variable.IsConstant)
      throw this.Unsupported(declarator, $"a typed array over an ArrayBuffer in a variable that is not const");

    // A length that is no multiple of the width throws the RangeError where the view is made (ECMA-262 §23.2.5.1.3).
    var creation = (NewExpression)declarator.Init!;
    if (view.Element.Size > 1 && !this.KnownLength(creation)) {
      var message = $"byte length of {((Identifier)creation.Callee).Name} should be a multiple of {view.Element.Size}";
      var rest = new IrBinary(IrBinaryOp.Remainder, new IrArrayLength(view.Bytes), I32(view.Element.Size));
      into.Add(new IrIf(new IrBinary(IrBinaryOp.NotEqual, rest, I32(0)), new IrBlock([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException),
        IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst(message)]))]), null));
    }

    this._typedViews[variable] = view;
    return true;
  }

  /// <summary>
  /// The byte position of an element wider than a byte of a typed array over a buffer: its index times the width. An index whose
  /// product leaves the int32 names no element and traps, rather than wrapping onto one: 2^30 times 4 is not 0.
  /// </summary>
  private static IrExpr BytePosition(IrExpr index, IrType element) {
    var at = Convert(index, IrType.I32);
    var fits = at is IrConst { Value: var value } && value is >= 0 and <= int.MaxValue / 8;
    return new IrBinary(fits ? IrBinaryOp.Multiply : IrBinaryOp.MultiplyChecked, at, I32(element.Size));
  }

  /// <summary>
  /// An element of a typed array over a buffer (#2926), as ECMA-262 §25.1.3.15 GetValueFromBuffer reads it in the byte order of
  /// the platform, which is little-endian on every host of the targets: one byte as it is, a wider element as the load of its width.
  /// </summary>
  private static IrExpr LoadOver((IrExpr Bytes, IrType Element) view, IrExpr index)
    => view.Element.Size == 1 ? Convert(new IrArrayLoad(view.Bytes, index), view.Element)
      : new IrIntrinsic(IrIntrinsicOp.LoadLittle, view.Element, [view.Bytes, BytePosition(index, view.Element)]);

  /// <summary>The store of an element of a typed array over a buffer (#2926), SetValueInBuffer in little-endian order.</summary>
  private static IrStmt StoreOver((IrExpr Bytes, IrType Element) view, IrExpr index, IrExpr value)
    => view.Element.Size == 1 ? new IrStore(view.Bytes, index, Convert(value, IrType.U8))
      : new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [view.Bytes, BytePosition(index, view.Element), value]));

}
