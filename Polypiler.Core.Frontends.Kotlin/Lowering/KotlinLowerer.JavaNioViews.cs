using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The typed views of a <c>java.nio.ByteBuffer</c> (#4382) - <c>asShortBuffer()</c>, <c>asIntBuffer()</c>,
/// <c>asLongBuffer()</c>, <c>asFloatBuffer()</c>, <c>asDoubleBuffer()</c> - as the JDK's views have them: a class of
/// the module for each type over the bytes of the buffer, which it shares, from the buffer's position on; its
/// position, its limit and its capacity counted in values, the byte order the buffer's at the time of the call.
/// A relative get or put past the limit throws <c>BufferUnderflowException</c> or <c>BufferOverflowException</c>, an
/// index outside the limit <c>IndexOutOfBoundsException</c>. And <c>duplicate()</c>: a buffer of the same bytes,
/// position and limit, big-endian, as the JDK documents it.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.nio views

  /// <summary>The classes of the views, by the name of the value they hold (<c>Short</c>, <c>Float</c> …), made at the first use.</summary>
  private readonly Dictionary<string, Container> _bufferViews = new(System.StringComparer.Ordinal);

  /// <summary>The name of the value of a view's class (<c>ShortBuffer</c> is <c>Short</c>), or <see langword="null"/>.</summary>
  private static string? ViewValueNamed(string name) => name is "ShortBuffer" or "IntBuffer" or "LongBuffer" or "FloatBuffer" or "DoubleBuffer" ? name[..^"Buffer".Length] : null;

  /// <summary>The name of the value of a view type, or <see langword="null"/> for any other type.</summary>
  private string? ViewValue(IrType type) => this._bufferViews.FirstOrDefault(pair => type == IrType.Object(pair.Value.Type!)).Key;

  private bool IsBufferView(IrType type) => this.ViewValue(type) is not null;

  /// <summary>The class of the views of a value: the bytes, the index of its first byte, the position, the limit and the capacity in values, the order.</summary>
  private Container BufferViewClass(string value, KNode at) {
    if (this._bufferViews.TryGetValue(value, out var made))
      return made;

    return this._bufferViews[value] = this.LibraryClass(value + "Buffer", [
      ("bytes", TypeRef("ByteArray"), IrType.Array(IrType.I8)), ("offset", TypeRef("Int"), IrType.I32), ("position", TypeRef("Int"), IrType.I32),
      ("limit", TypeRef("Int"), IrType.I32), ("capacity", TypeRef("Int"), IrType.I32), ("little", TypeRef("Boolean"), IrType.Bool)
    ], at, ["position", "limit"]);
  }

  private IrType BufferViewType(string value, KNode at) => IrType.Object(this.BufferViewClass(value, at).Type!);

  private IrExpr ViewField(string value, IrExpr view, int index) => new IrFieldLoad(view, this._bufferViews[value].Fields[index]);

  private IrStmt SetViewField(string value, IrExpr view, int index, IrExpr stored) => new IrFieldStore(view, this._bufferViews[value].Fields[index], stored);

  /// <summary><c>b.asShortBuffer()</c> and its siblings: a view over the bytes from b's position to its limit, in b's order.</summary>
  private IrExpr NewBufferView(string value, IrExpr buffer, KNode at) {
    var type = this.BufferViewType(value, at);
    var size = _bufferValues[value].Size;
    var held = this.Once(buffer, "buffer");
    var capacity = Binary(IrBinaryOp.Divide, Binary(IrBinaryOp.Subtract, this.BufferLimit(held), this.BufferPosition(held)), Integer(size));
    var count = this.Once(capacity, "capacity");
    return new IrNew(type, this._bufferViews[value].Type!.Constructors[0], [this.BufferBytes(held), this.BufferPosition(held), Integer(0), count, count, this.BufferLittle(held)]);
  }

  /// <summary><c>b.duplicate()</c>: the same bytes, position and limit, big-endian, direct where b is.</summary>
  private IrExpr DuplicateBuffer(IrExpr buffer)
    => new IrNew(buffer.Type, this._byteBuffer!.Type!.Constructors[0], [this.BufferBytes(buffer), this.BufferPosition(buffer), this.BufferLimit(buffer), False, this.BufferDirect(buffer)]);

  /// <summary>The functions of a view, or <see langword="null"/> for a name it has none of; those the JDK declares to return the view return it.</summary>
  private IrExpr? BufferViewCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var value = this.ViewValue(receiver.Type)!;
    var element = _bufferValues[value].Type;
    var view = this.Once(receiver, "view");
    IrExpr Done(params IrStmt[] changes) {
      this._pending.AddRange(changes);
      return view;
    }

    switch (member.Name, arguments.Count) {
      case ("position", 0):
        return this.ViewField(value, view, 2);
      case ("position", 1):
        return new IrCall(this.ViewMoved(value, false, call), view.Type, [view, this.IntArgument(arguments[0])]);
      case ("limit", 0):
        return this.ViewField(value, view, 3);
      case ("limit", 1):
        return new IrCall(this.ViewMoved(value, true, call), view.Type, [view, this.IntArgument(arguments[0])]);
      case ("capacity", 0):
        return this.ViewField(value, view, 4);
      case ("remaining", 0):
        return Binary(IrBinaryOp.Subtract, this.ViewField(value, view, 3), this.ViewField(value, view, 2));
      case ("hasRemaining", 0):
        return Binary(IrBinaryOp.Less, this.ViewField(value, view, 2), this.ViewField(value, view, 3));
      case ("rewind", 0):
        return Done(this.SetViewField(value, view, 2, Integer(0)));
      case ("clear", 0):
        return Done(this.SetViewField(value, view, 2, Integer(0)), this.SetViewField(value, view, 3, this.ViewField(value, view, 4)));
      case ("flip", 0):
        return Done(this.SetViewField(value, view, 3, this.ViewField(value, view, 2)), this.SetViewField(value, view, 2, Integer(0)));
      case ("order", 0):
        return new IrNew(this.ByteOrderType(member), this.ByteOrderClass(member).Type!.Constructors[0], [this.ViewField(value, view, 5)]);
    }

    if (member.Name is not ("get" or "put"))
      return null;

    var put = member.Name == "put";
    if (arguments.Count == 0)
      return put ? null : new IrCall(this.ViewAccess(value, false, false, call), element, [view]);

    // The first argument tells a bulk get or put of an array of the values from one value or index.
    var first = this.Value(this.Expression(arguments[0], arguments.Count == 3 ? null : put && arguments.Count == 1 ? element : IrType.I32));
    if (first.Type == IrType.Array(element)) {
      if (arguments.Count is not (1 or 3))
        return null;

      var array = this.Once(first, "array");
      IrExpr offset = arguments.Count == 3 ? this.IntArgument(arguments[1]) : Integer(0);
      IrExpr length = arguments.Count == 3 ? this.IntArgument(arguments[2]) : new IrArrayLength(array);
      return new IrCall(this.ViewBulk(value, put, call), view.Type, [view, array, offset, length]);
    }

    return (put, arguments.Count) switch {
      (false, 1) => new IrCall(this.ViewAccess(value, false, true, call), element, [view, this.Coerce(first, IrType.I32, arguments[0])]),
      (true, 1) => new IrCall(this.ViewAccess(value, true, false, call), view.Type, [view, this.Coerce(first, element, arguments[0])]),
      (true, 2) => new IrCall(this.ViewAccess(value, true, true, call), view.Type, [
        view, this.Coerce(first, IrType.I32, arguments[0]), this.Coerce(this.Expression(arguments[1], element), element, arguments[1])
      ]),
      _ => null
    };
  }

  /// <summary>
  /// <c>position(n)</c> or <c>limit(n)</c> of a view, with the JDK's <c>IllegalArgumentException</c> where the position is past
  /// the limit or the limit past the capacity, or either below 0; a position past a new limit moves back to it.
  /// </summary>
  private string ViewMoved(string value, bool limit, KNode at) {
    var type = this.BufferViewType(value, at);
    return this.Helper($"java view {value} {(limit ? "limit" : "position")}", type, [new IrLocal("view", type), new IrLocal("value", IrType.I32)], parameters => {
      var (view, moved) = (Local(parameters[0]), Local(parameters[1]));
      var (name, bound, boundName) = limit ? ("newLimit", this.ViewField(value, view, 4), "capacity") : ("newPosition", this.ViewField(value, view, 3), "limit");
      List<IrStmt> body = [
        new IrIf(Binary(IrBinaryOp.Greater, moved, bound), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst($"{name} > {boundName}: ("), Decimal(moved), new IrStrConst(" > "), Decimal(bound), new IrStrConst(")"))))
        ]), null),
        new IrIf(Binary(IrBinaryOp.Less, moved, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst($"{name} < 0: ("), Decimal(moved), new IrStrConst(" < 0)"))))
        ]), null),
        this.SetViewField(value, view, limit ? 3 : 2, moved)
      ];
      if (limit)
        body.Add(new IrIf(Binary(IrBinaryOp.Greater, this.ViewField(value, view, 2), moved), new IrBlock([this.SetViewField(value, view, 2, moved)]), null));

      body.Add(new IrReturn(view));
      return body;
    });
  }

  /// <summary>
  /// A get or a put of one value of a view: relative at its position, which moves on, or absolute at an index below
  /// its limit; at the view's offset plus the index times the value's size in the bytes, in the view's order.
  /// </summary>
  private string ViewAccess(string value, bool put, bool absolute, KNode at) {
    var type = this.BufferViewType(value, at);
    var (element, size) = _bufferValues[value];
    var parameters = new List<IrLocal> { new("view", type) };
    if (absolute)
      parameters.Add(new IrLocal("index", IrType.I32));
    if (put)
      parameters.Add(new IrLocal("value", element));

    return this.Helper($"java view {value} {(put ? "put" : "get")} {(absolute ? "at" : "next")}", put ? type : element, parameters, locals => {
      var view = Local(locals[0]);
      var index = new IrLocal("at", IrType.I32);
      var (position, limit) = (this.ViewField(value, view, 2), this.ViewField(value, view, 3));
      List<IrStmt> body = absolute
        ? [
          new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, Local(locals[1]), Integer(0)), Binary(IrBinaryOp.GreaterOrEqual, Local(locals[1]), limit)), new IrBlock([ThrowIndex()]), null),
          new IrDeclare(index, Local(locals[1]))
        ]
        : [
          new IrIf(Binary(IrBinaryOp.GreaterOrEqual, position, limit), new IrBlock([ThrowBufferEnd()]), null),
          new IrDeclare(index, position),
          this.SetViewField(value, view, 2, Binary(IrBinaryOp.Add, Local(index), Integer(1)))
        ];
      var bytes = this.ViewField(value, view, 0);
      var first = Binary(IrBinaryOp.Add, this.ViewField(value, view, 1), Binary(IrBinaryOp.Multiply, Local(index), Integer(size)));
      var little = this.ViewField(value, view, 5);
      if (put) {
        body.Add(new IrExprStmt(new IrCall(this.BytesStore(element, size), IrType.Void, [bytes, first, little, Local(locals[^1])])));
        body.Add(new IrReturn(view));
      } else {
        body.Add(new IrReturn(new IrCall(this.BytesLoad(element, size), element, [bytes, first, little])));
      }

      return body;
    });
  }

  /// <summary>
  /// <c>get(dst, offset, length)</c> and <c>put(src, offset, length)</c> of a view: the range checked against the array,
  /// then against what remains, then each value copied in the view's order and the position moved past them.
  /// </summary>
  private string ViewBulk(string value, bool put, KNode at) {
    var type = this.BufferViewType(value, at);
    var (element, size) = _bufferValues[value];
    var arrayType = IrType.Array(element);
    return this.Helper($"java view {value} {(put ? "put" : "get")} array", type,
      [new IrLocal("view", type), new IrLocal("array", arrayType), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
        var (view, array, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]));
        var (position, limit) = (this.ViewField(value, view, 2), this.ViewField(value, view, 3));
        var step = new IrLocal("step", IrType.I32);
        var first = Binary(IrBinaryOp.Add, this.ViewField(value, view, 1), Binary(IrBinaryOp.Multiply, Binary(IrBinaryOp.Add, position, Local(step)), Integer(size)));
        var (bytes, little) = (this.ViewField(value, view, 0), this.ViewField(value, view, 5));
        var inArray = Binary(IrBinaryOp.Add, offset, Local(step));
        IrStmt copy = put
          ? new IrExprStmt(new IrCall(this.BytesStore(element, size), IrType.Void, [bytes, first, little, new IrArrayLoad(array, inArray)]))
          : new IrStore(array, inArray, new IrCall(this.BytesLoad(element, size), element, [bytes, first, little]));
        return [
          new IrIf(OutsideRange(offset, length, new IrArrayLength(array)), new IrBlock([ThrowIndex()]), null),
          new IrIf(Binary(IrBinaryOp.Greater, length, Binary(IrBinaryOp.Subtract, limit, position)), new IrBlock([ThrowBufferEnd()]), null),
          new IrDeclare(step, Integer(0)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(step), length), new IrBlock([copy, Increment(step)])),
          this.SetViewField(value, view, 2, Binary(IrBinaryOp.Add, position, length)),
          new IrReturn(view)
        ];
      });
  }

  /// <summary>
  /// <c>equals</c> of two buffers or two views of one type (#4382): as many values remain in both, and those from the
  /// position of each to its limit are equal in turn; of two numbers of floating point, unlike <c>Double.equals</c>,
  /// NaN and NaN, and 0.0 and -0.0 are. The orders and the bytes before the positions do not count.
  /// </summary>
  private string BufferEquals(IrType type) {
    var value = this.ViewValue(type);
    var (element, size) = _bufferValues[value ?? ""];
    IrExpr Position(IrExpr buffer) => value is null ? this.BufferPosition(buffer) : this.ViewField(value, buffer, 2);
    IrExpr Remaining(IrExpr buffer) => Binary(IrBinaryOp.Subtract, value is null ? this.BufferLimit(buffer) : this.ViewField(value, buffer, 3), Position(buffer));
    IrExpr Load(IrExpr buffer, IrExpr step) {
      var index = Binary(IrBinaryOp.Add, Position(buffer), step);
      return value is null ? new IrArrayLoad(this.BufferBytes(buffer), index)
        : new IrCall(this.BytesLoad(element, size), element, [this.ViewField(value, buffer, 0), Binary(IrBinaryOp.Add, this.ViewField(value, buffer, 1), Binary(IrBinaryOp.Multiply, index, Integer(size))), this.ViewField(value, buffer, 5)]);
    }

    return this.Helper($"java {value}buffer equals", IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
      var (a, b) = (Local(parameters[0]), Local(parameters[1]));
      var (step, left, right) = (new IrLocal("step", IrType.I32), new IrLocal("left", element), new IrLocal("right", element));
      IrExpr IsNaN(IrLocal number) => new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [Local(number)]);
      var same = element.IsFloat
        ? Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Equal, Local(left), Local(right)), Binary(IrBinaryOp.LogicalAnd, IsNaN(left), IsNaN(right)))
        : this.Same(Local(left), Local(right), element);
      return [
        new IrIf(Binary(IrBinaryOp.NotEqual, Remaining(a), Remaining(b)), new IrBlock([new IrReturn(False)]), null),
        new IrDeclare(step, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(step), Remaining(a)), new IrBlock([
          new IrDeclare(left, Load(a, Local(step))),
          new IrDeclare(right, Load(b, Local(step))),
          new IrIf(Not(same), new IrBlock([new IrReturn(False)]), null),
          Increment(step)
        ])),
        new IrReturn(True)
      ];
    });
  }

  #endregion

}
