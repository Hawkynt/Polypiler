using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.nio.ByteBuffer</c> and <c>java.nio.ByteOrder</c> (#2726), as the JDK's heap buffer has them:
/// a class <c>ByteBuffer</c> of the module over a <c>ByteArray</c> it shares with <c>wrap</c> and
/// <c>array()</c>, with its position, its limit and its byte order, big-endian until <c>order</c>
/// changes it; and functions of the module for the members, which check the bounds as <c>Buffer</c>
/// does: an <c>IllegalArgumentException</c> with the JDK's message for a position or a limit outside,
/// an <c>IndexOutOfBoundsException</c> for an index, and a <c>BufferUnderflowException</c> or a
/// <c>BufferOverflowException</c> where the relative get or put runs past the limit.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.nio.ByteBuffer

  /// <summary>The class of the buffers, made at the first use.</summary>
  private Container? _byteBuffer;

  /// <summary>The class of the byte orders, made at the first use.</summary>
  private Container? _byteOrder;

  /// <summary>The types a buffer reads and writes, by the name of the member without <c>get</c> and <c>put</c>, with the bytes each takes.</summary>
  private static readonly Dictionary<string, (IrType Type, int Size)> _bufferValues = new(System.StringComparer.Ordinal) {
    [""] = (IrType.I8, 1), ["Short"] = (IrType.I16, 2), ["Int"] = (IrType.I32, 4), ["Long"] = (IrType.I64, 8), ["Float"] = (IrType.F32, 4), ["Double"] = (IrType.F64, 8)
  };

  /// <summary>Whether a type is the class of the buffers.</summary>
  private bool IsByteBuffer(IrType type) => this._byteBuffer is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a type is the class of the byte orders.</summary>
  private bool IsByteOrder(IrType type) => this._byteOrder is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a simple name stands for the class of <c>java.nio</c> of that name: imported by its name or with <c>java.nio.*</c>, and no class of the program of the name.</summary>
  private bool ImportsJavaNio(string name) => this._imports.Any(import => import == "java.nio." + name || import == "java.nio.*") && this.TypeNamed(name) is null;

  /// <summary>The type of a name of a class of <c>java.nio</c> the subset has, or <see langword="null"/>.</summary>
  private IrType? JavaNioTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.nio.ByteBuffer" => this.ByteBufferType(type),
    "ByteBuffer" when this.ImportsJavaNio("ByteBuffer") => this.ByteBufferType(type),
    "java.nio.ByteOrder" => this.ByteOrderType(type),
    "ByteOrder" when this.ImportsJavaNio("ByteOrder") => this.ByteOrderType(type),
    _ when type.Name.StartsWith("java.nio.", System.StringComparison.Ordinal) && ViewValueNamed(type.Name["java.nio.".Length..]) is { } value => this.BufferViewType(value, type),
    _ when ViewValueNamed(type.Name) is { } value && this.ImportsJavaNio(type.Name) => this.BufferViewType(value, type),
    _ => null
  };

  /// <summary>The class of the buffers: the bytes, the position, the limit, the order and whether <c>allocateDirect</c> made it.</summary>
  private Container ByteBufferClass(KNode at) => this._byteBuffer ??= this.LibraryClass("ByteBuffer", [
    ("bytes", TypeRef("ByteArray"), IrType.Array(IrType.I8)), ("position", TypeRef("Int"), IrType.I32), ("limit", TypeRef("Int"), IrType.I32),
    ("little", TypeRef("Boolean"), IrType.Bool), ("direct", TypeRef("Boolean"), IrType.Bool)
  ], at, ["position", "limit", "little"]);

  /// <summary>The class of the byte orders: whether the lowest byte comes first.</summary>
  private Container ByteOrderClass(KNode at) => this._byteOrder ??= this.LibraryClass("ByteOrder", [("little", TypeRef("Boolean"), IrType.Bool)], at);

  private IrType ByteBufferType(KNode at) => IrType.Object(this.ByteBufferClass(at).Type!);

  private IrType ByteOrderType(KNode at) => IrType.Object(this.ByteOrderClass(at).Type!);

  private IrExpr BufferBytes(IrExpr buffer) => new IrFieldLoad(buffer, this._byteBuffer!.Fields[0]);

  private IrExpr BufferPosition(IrExpr buffer) => new IrFieldLoad(buffer, this._byteBuffer!.Fields[1]);

  private IrExpr BufferLimit(IrExpr buffer) => new IrFieldLoad(buffer, this._byteBuffer!.Fields[2]);

  private IrExpr BufferLittle(IrExpr buffer) => new IrFieldLoad(buffer, this._byteBuffer!.Fields[3]);

  private IrExpr BufferDirect(IrExpr buffer) => new IrFieldLoad(buffer, this._byteBuffer!.Fields[4]);

  private IrStmt SetPosition(IrExpr buffer, IrExpr value) => new IrFieldStore(buffer, this._byteBuffer!.Fields[1], value);

  private IrStmt SetLimit(IrExpr buffer, IrExpr value) => new IrFieldStore(buffer, this._byteBuffer!.Fields[2], value);

  /// <summary>Whether an order is little-endian.</summary>
  private IrExpr OrderLittle(IrExpr order) => new IrFieldLoad(order, this._byteOrder!.Fields[0]);

  private IrExpr NewByteOrder(bool little, KNode at) {
    var type = this.ByteOrderClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [little ? True : False]);
  }

  /// <summary>
  /// <c>ByteBuffer.allocate(n)</c>, <c>allocateDirect(n)</c>, <c>wrap(a)</c>, <c>wrap(a, offset, length)</c>
  /// and <c>ByteOrder.nativeOrder()</c>, by the simple or the qualified name of the class;
  /// <see langword="null"/> for any other call.
  /// </summary>
  private IrExpr? JavaNioStatic(KMember member, KCall call) {
    var owner = member.Receiver switch {
      KName { Name: var name } when this.Scope.Find(name) is null && this.ImportsJavaNio(name) => name,
      KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "nio" }, Name: var qualified } when this.Scope.Find("java") is null => qualified,
      _ => null
    };
    if (owner is not ("ByteBuffer" or "ByteOrder") || call.Trailing is not null || call.Arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var arguments = call.Arguments;
    switch (owner, member.Name, arguments.Count) {
      case ("ByteBuffer", "allocate" or "allocateDirect", 1): {
        var size = this.Coerce(this.Expression(arguments[0], IrType.I32), IrType.I32, arguments[0]);
        return new IrCall(this.BufferAllocate(call), this.ByteBufferType(call), [size, member.Name == "allocateDirect" ? True : False]);
      }
      case ("ByteBuffer", "wrap", 1 or 3): {
        var bytes = this.ByteArrayArgument(arguments[0], "wrap");
        var held = this.Once(bytes, "bytes");
        IrExpr offset = arguments.Count == 3 ? this.Coerce(this.Expression(arguments[1], IrType.I32), IrType.I32, arguments[1]) : Integer(0);
        IrExpr length = arguments.Count == 3 ? this.Coerce(this.Expression(arguments[2], IrType.I32), IrType.I32, arguments[2]) : new IrArrayLength(held);
        return new IrCall(this.BufferWrap(call), this.ByteBufferType(call), [held, offset, length]);
      }
      case ("ByteOrder", "nativeOrder", 0):
        // The JDK's native order on the platforms .NET runs on, x86 and ARM: little-endian.
        return this.NewByteOrder(true, call);
      default:
        throw Refuse(KotlinFrontend.Function, call, $"{owner}.{member.Name} of {arguments.Count} arguments is outside the imported subset");
    }
  }

  /// <summary><c>ByteOrder.BIG_ENDIAN</c> and <c>ByteOrder.LITTLE_ENDIAN</c>, by the simple or the qualified name; <see langword="null"/> for any other member.</summary>
  private IrExpr? JavaNioConstant(KMember member) {
    var owner = member.Receiver switch {
      KName { Name: var name } when this.Scope.Find(name) is null && this.ImportsJavaNio(name) => name,
      KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "nio" }, Name: var qualified } when this.Scope.Find("java") is null => qualified,
      _ => null
    };
    return (owner, member.Name) switch {
      ("ByteOrder", "BIG_ENDIAN") => this.NewByteOrder(false, member),
      ("ByteOrder", "LITTLE_ENDIAN") => this.NewByteOrder(true, member),
      ("ByteOrder" or "ByteBuffer", _) => throw Refuse(KotlinFrontend.Function, member, $"the member '{member.Name}' of java.nio.{owner} is outside the imported subset"),
      _ => null
    };
  }

  /// <summary>An argument that must be a <c>ByteArray</c>.</summary>
  private IrExpr ByteArrayArgument(KExpression argument, string member) {
    var bytes = this.Value(this.Expression(argument, IrType.Array(IrType.I8)));
    return bytes.Type == IrType.Array(IrType.I8) ? bytes
      : throw Refuse(KotlinFrontend.Function, argument, $"{member} of a {Spelled(bytes.Type)}, which is no ByteArray, is outside the imported subset");
  }

  /// <summary>An argument that must be an <c>Int</c>.</summary>
  private IrExpr IntArgument(KExpression argument) => this.Coerce(this.Expression(argument, IrType.I32), IrType.I32, argument);

  /// <summary>
  /// <c>b.getInt()</c> and the other functions of a buffer, or <see langword="null"/> for a name it has
  /// none of. Those that the JDK declares to return the buffer return it, so that calls chain.
  /// </summary>
  private IrExpr? ByteBufferCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var buffer = this.Once(receiver, "buffer");
    var type = receiver.Type;
    IrExpr Done(IrStmt change) {
      this._pending.Add(change);
      return buffer;
    }

    var name = member.Name;
    switch (name, arguments.Count) {
      case ("order", 0):
        return new IrNew(this.ByteOrderType(member), this._byteOrder!.Type!.Constructors[0], [this.BufferLittle(buffer)]);
      case ("order", 1): {
        var order = this.Value(this.Expression(arguments[0], this.ByteOrderType(member)));
        if (!this.IsByteOrder(order.Type))
          throw Refuse(KotlinFrontend.Function, arguments[0], $"order of a {Spelled(order.Type)}, which is no ByteOrder, is outside the imported subset");

        return Done(new IrFieldStore(buffer, this._byteBuffer!.Fields[3], this.OrderLittle(order)));
      }
      case ("position", 0):
        return this.BufferPosition(buffer);
      case ("position", 1):
        return new IrCall(this.BufferMoved(call), type, [buffer, this.IntArgument(arguments[0])]);
      case ("limit", 0):
        return this.BufferLimit(buffer);
      case ("limit", 1):
        return new IrCall(this.BufferLimited(call), type, [buffer, this.IntArgument(arguments[0])]);
      case ("capacity", 0):
        return new IrArrayLength(this.BufferBytes(buffer));
      case ("remaining", 0):
        return Binary(IrBinaryOp.Subtract, this.BufferLimit(buffer), this.BufferPosition(buffer));
      case ("hasRemaining", 0):
        return Binary(IrBinaryOp.Less, this.BufferPosition(buffer), this.BufferLimit(buffer));
      case ("rewind", 0):
        return Done(this.SetPosition(buffer, Integer(0)));
      case ("clear", 0):
        this._pending.Add(this.SetPosition(buffer, Integer(0)));
        return Done(this.SetLimit(buffer, new IrArrayLength(this.BufferBytes(buffer))));
      case ("flip", 0):
        this._pending.Add(this.SetLimit(buffer, this.BufferPosition(buffer)));
        return Done(this.SetPosition(buffer, Integer(0)));
      case ("array", 0):
        return this.BufferBytes(buffer);
      case ("arrayOffset", 0):
        return Integer(0);
      case ("hasArray", 0):
        return True;
      case ("isDirect", 0):
        return this.BufferDirect(buffer);
      case ("toString", 0):
        return new IrCall(this.BufferText(call), IrType.String, [buffer]);
      case ("duplicate", 0):
        return this.DuplicateBuffer(buffer);
      case ("asShortBuffer" or "asIntBuffer" or "asLongBuffer" or "asFloatBuffer" or "asDoubleBuffer", 0):
        return this.NewBufferView(name[2..^"Buffer".Length], buffer, call);
    }

    if (name is "get" or "put" && arguments.Count > 0) {
      // The first argument tells a bulk get or put of a ByteArray from one of a byte at an index.
      var first = this.Value(this.Expression(arguments[0], arguments.Count == 3 ? null : name == "put" && arguments.Count == 1 ? IrType.I8 : IrType.I32));
      if (first.Type == IrType.Array(IrType.I8)) {
        if (arguments.Count is not (1 or 3))
          return null;

        var held = this.Once(first, "bytes");
        IrExpr offset = arguments.Count == 3 ? this.IntArgument(arguments[1]) : Integer(0);
        IrExpr length = arguments.Count == 3 ? this.IntArgument(arguments[2]) : new IrArrayLength(held);
        return new IrCall(this.BufferBulk(name == "put", call), type, [buffer, held, offset, length]);
      }

      return (name, arguments.Count) switch {
        ("get", 1) => new IrCall(this.BufferGet(IrType.I8, 1, true, call), IrType.I8, [buffer, this.Coerce(first, IrType.I32, arguments[0])]),
        ("put", 1) => new IrCall(this.BufferPut(IrType.I8, 1, false, call), type, [buffer, this.Coerce(first, IrType.I8, arguments[0])]),
        ("put", 2) => new IrCall(this.BufferPut(IrType.I8, 1, true, call), type, [
          buffer, this.Coerce(first, IrType.I32, arguments[0]), this.Coerce(this.Expression(arguments[1], IrType.I8), IrType.I8, arguments[1])
        ]),
        _ => null
      };
    }

    if ((name.StartsWith("get", System.StringComparison.Ordinal) || name.StartsWith("put", System.StringComparison.Ordinal)) && _bufferValues.TryGetValue(name[3..], out var value)) {
      var put = name.StartsWith("put", System.StringComparison.Ordinal);
      var count = arguments.Count - (put ? 1 : 0);
      if (count is not (0 or 1))
        return null;

      IrExpr? index = count == 1 ? this.IntArgument(arguments[0]) : null;
      if (!put)
        return new IrCall(this.BufferGet(value.Type, value.Size, index is not null, call), value.Type, index is null ? [buffer] : [buffer, index]);

      var stored = this.Coerce(this.Expression(arguments[^1], value.Type), value.Type, arguments[^1]);
      return new IrCall(this.BufferPut(value.Type, value.Size, index is not null, call), type, index is null ? [buffer, stored] : [buffer, index, stored]);
    }

    return null;
  }


  /// <summary>
  /// The properties Kotlin makes of the getters of a buffer: <c>isDirect</c>, and <c>short</c>, <c>int</c>,
  /// <c>long</c>, <c>float</c> and <c>double</c> for the relative <c>getShort()</c> and its siblings;
  /// <see langword="null"/> for any other name.
  /// </summary>
  private IrExpr? ByteBufferProperty(IrExpr receiver, KMember member) {
    if (member.Name == "isDirect")
      return this.BufferDirect(receiver);

    var getter = member.Name is "short" or "int" or "long" or "float" or "double" ? char.ToUpperInvariant(member.Name[0]) + member.Name[1..] : null;
    if (getter is null)
      return null;

    var (type, size) = _bufferValues[getter];
    return new IrCall(this.BufferGet(type, size, false, member), type, [receiver]);
  }

  /// <summary>The members of a byte order: <c>toString()</c>, or <see langword="null"/>.</summary>
  private IrExpr? ByteOrderCall(IrExpr receiver, KMember member, KCall call)
    => member.Name == "toString" && call.Arguments.Count == 0 && call.Trailing is null ? this.OrderText(receiver) : null;

  /// <summary>The name of a byte order, as <c>ByteOrder.toString</c> gives it.</summary>
  private IrExpr OrderText(IrExpr order) => new IrConditional(this.OrderLittle(order), new IrStrConst("LITTLE_ENDIAN"), new IrStrConst("BIG_ENDIAN"));

  /// <summary>A refusal of a member of a buffer or an order the subset does not have.</summary>
  private static KotlinRefusal JavaNioMemberRefused(KNode at, string type, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of java.nio.{type} is outside the imported subset");

  /// <summary>A new exception of the library class of no message.</summary>
  private static IrExpr Thrown(IrClassType type) => new IrNew(IrType.Object(type), IrExceptionClass.Constructor(type, 0), []);

  /// <summary><c>BufferUnderflowException</c> and <c>BufferOverflowException</c>: unchecked exceptions of no message, which a catch of <c>RuntimeException</c> selects.</summary>
  private static IrStmt ThrowBufferEnd() => new IrThrow(Thrown(IrExceptionClass.Exception));

  /// <summary><c>allocate(n)</c>: a buffer of <c>n</c> zeros, its limit its capacity; a capacity below 0 is the JDK's <c>IllegalArgumentException</c>.</summary>
  private string BufferAllocate(KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer allocate", type, [new IrLocal("capacity", IrType.I32), new IrLocal("direct", IrType.Bool)], parameters => {
      var capacity = Local(parameters[0]);
      return [
        new IrIf(Binary(IrBinaryOp.Less, capacity, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("capacity < 0: ("), Decimal(capacity), new IrStrConst(" < 0)"))))
        ]), null),
        new IrReturn(new IrNew(type, this._byteBuffer!.Type!.Constructors[0], [new IrNewArray(IrType.Array(IrType.I8), capacity), Integer(0), capacity, False, Local(parameters[1])]))
      ];
    });
  }

  /// <summary>The bounds of <c>Objects.checkFromIndexSize</c>: whether <c>offset</c> and <c>length</c> leave the range of a size.</summary>
  private static IrExpr OutsideRange(IrExpr offset, IrExpr length, IrExpr size)
    => Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, offset, Integer(0)), Binary(IrBinaryOp.Less, length, Integer(0))),
      Binary(IrBinaryOp.Greater, length, Binary(IrBinaryOp.Subtract, size, offset)));

  private static IrStmt ThrowIndex() => new IrThrow(Thrown(IrExceptionClass.IndexOutOfRangeException));

  /// <summary><c>wrap(a, offset, length)</c>: a buffer over the array itself, its position the offset and its limit the end of the range.</summary>
  private string BufferWrap(KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer wrap", type, [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
      var (bytes, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      return [
        new IrIf(OutsideRange(offset, length, new IrArrayLength(bytes)), new IrBlock([ThrowIndex()]), null),
        new IrReturn(new IrNew(type, this._byteBuffer!.Type!.Constructors[0], [bytes, offset, Binary(IrBinaryOp.Add, offset, length), False, False]))
      ];
    });
  }

  /// <summary><c>position(n)</c>: the position set, or the JDK's <c>IllegalArgumentException</c> where it is past the limit or below 0.</summary>
  private string BufferMoved(KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer position", type, [new IrLocal("buffer", type), new IrLocal("position", IrType.I32)], parameters => {
      var (buffer, position) = (Local(parameters[0]), Local(parameters[1]));
      return [
        new IrIf(Binary(IrBinaryOp.Greater, position, this.BufferLimit(buffer)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("newPosition > limit: ("), Decimal(position), new IrStrConst(" > "), Decimal(this.BufferLimit(buffer)), new IrStrConst(")"))))
        ]), null),
        new IrIf(Binary(IrBinaryOp.Less, position, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("newPosition < 0: ("), Decimal(position), new IrStrConst(" < 0)"))))
        ]), null),
        this.SetPosition(buffer, position),
        new IrReturn(buffer)
      ];
    });
  }

  /// <summary><c>limit(n)</c>: the limit set and a position past it moved back to it, or the JDK's <c>IllegalArgumentException</c> where it is past the capacity or below 0.</summary>
  private string BufferLimited(KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer limit", type, [new IrLocal("buffer", type), new IrLocal("limit", IrType.I32)], parameters => {
      var (buffer, limit) = (Local(parameters[0]), Local(parameters[1]));
      var capacity = new IrArrayLength(this.BufferBytes(buffer));
      return [
        new IrIf(Binary(IrBinaryOp.Greater, limit, capacity), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("newLimit > capacity: ("), Decimal(limit), new IrStrConst(" > "), Decimal(capacity), new IrStrConst(")"))))
        ]), null),
        new IrIf(Binary(IrBinaryOp.Less, limit, Integer(0)), new IrBlock([
          new IrThrow(this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("newLimit < 0: ("), Decimal(limit), new IrStrConst(" < 0)"))))
        ]), null),
        this.SetLimit(buffer, limit),
        new IrIf(Binary(IrBinaryOp.Greater, this.BufferPosition(buffer), limit), new IrBlock([this.SetPosition(buffer, limit)]), null),
        new IrReturn(buffer)
      ];
    });
  }

  /// <summary>
  /// The index of the next <paramref name="size"/> bytes, the position moved past them: a relative get or
  /// put; where fewer remain a <c>BufferUnderflowException</c> or a <c>BufferOverflowException</c>.
  /// </summary>
  private string BufferNext(int size, KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer next " + size, IrType.I32, [new IrLocal("buffer", type)], parameters => {
      var buffer = Local(parameters[0]);
      var index = new IrLocal("index", IrType.I32);
      return [
        new IrIf(Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Subtract, this.BufferLimit(buffer), this.BufferPosition(buffer)), Integer(size)), new IrBlock([ThrowBufferEnd()]), null),
        new IrDeclare(index, this.BufferPosition(buffer)),
        this.SetPosition(buffer, Binary(IrBinaryOp.Add, Local(index), Integer(size))),
        new IrReturn(Local(index))
      ];
    });
  }

  /// <summary>An index of an absolute get or put of <paramref name="size"/> bytes, checked as <c>Buffer.checkIndex</c> checks it: below the limit with room for all of them.</summary>
  private string BufferIndex(int size, KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer index " + size, IrType.I32, [new IrLocal("buffer", type), new IrLocal("index", IrType.I32)], parameters => {
      var (buffer, index) = (Local(parameters[0]), Local(parameters[1]));
      return [
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, index, Integer(0)), Binary(IrBinaryOp.Greater, Integer(size), Binary(IrBinaryOp.Subtract, this.BufferLimit(buffer), index))),
          new IrBlock([ThrowIndex()]), null),
        new IrReturn(index)
      ];
    });
  }

  /// <summary>A get of a value: relative at the position, or absolute at an index, in the buffer's order.</summary>
  private string BufferGet(IrType value, int size, bool absolute, KNode at) {
    var type = this.ByteBufferType(at);
    IrLocal[] parameters = absolute ? [new IrLocal("buffer", type), new IrLocal("index", IrType.I32)] : [new IrLocal("buffer", type)];
    return this.Helper($"java buffer get {value} {(absolute ? "at" : "next")}", value, parameters, locals => {
      var buffer = Local(locals[0]);
      IrExpr index = absolute ? new IrCall(this.BufferIndex(size, at), IrType.I32, [buffer, Local(locals[1])]) : new IrCall(this.BufferNext(size, at), IrType.I32, [buffer]);
      return [new IrReturn(new IrCall(this.BytesLoad(value, size), value, [this.BufferBytes(buffer), index, this.BufferLittle(buffer)]))];
    });
  }

  /// <summary>A put of a value: relative at the position, or absolute at an index, in the buffer's order; the buffer returned.</summary>
  private string BufferPut(IrType value, int size, bool absolute, KNode at) {
    var type = this.ByteBufferType(at);
    IrLocal[] parameters = absolute
      ? [new IrLocal("buffer", type), new IrLocal("index", IrType.I32), new IrLocal("value", value)]
      : [new IrLocal("buffer", type), new IrLocal("value", value)];
    return this.Helper($"java buffer put {value} {(absolute ? "at" : "next")}", type, parameters, locals => {
      var buffer = Local(locals[0]);
      IrExpr index = absolute ? new IrCall(this.BufferIndex(size, at), IrType.I32, [buffer, Local(locals[1])]) : new IrCall(this.BufferNext(size, at), IrType.I32, [buffer]);
      return [
        new IrExprStmt(new IrCall(this.BytesStore(value, size), IrType.Void, [this.BufferBytes(buffer), index, this.BufferLittle(buffer), Local(locals[^1])])),
        new IrReturn(buffer)
      ];
    });
  }

  /// <summary>
  /// The value of a type whose <paramref name="size"/> bytes stand in a <c>ByteArray</c> from an index on,
  /// the lowest first where the flag says so and the highest first otherwise; a number is its IEEE 754
  /// encoding.
  /// </summary>
  private string BytesLoad(IrType value, int size) => this.Helper($"bytes load {value}", value,
    [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("index", IrType.I32), new IrLocal("little", IrType.Bool)], parameters => {
      var (bytes, index, little) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      if (size == 1)
        return [new IrReturn(new IrArrayLoad(bytes, index))];

      var pattern = new IrLocal("pattern", IrType.I64);
      var step = new IrLocal("step", IrType.I32);
      var at = Binary(IrBinaryOp.Add, index, new IrConditional(little, Binary(IrBinaryOp.Subtract, Integer(size - 1), Local(step)), Local(step)));
      var octet = Binary(IrBinaryOp.And, new IrConvert(IrType.I64, new IrArrayLoad(bytes, at)), new IrConst(IrType.I64, 0xFF));
      IrExpr result = value.Kind switch {
        IrTypeKind.F32 => new IrIntrinsic(IrIntrinsicOp.BitsFloat, IrType.F32, [new IrConvert(IrType.I32, Local(pattern))]),
        IrTypeKind.F64 => new IrIntrinsic(IrIntrinsicOp.BitsFloat, IrType.F64, [Local(pattern)]),
        IrTypeKind.I64 => Local(pattern),
        _ => new IrConvert(value, Local(pattern))
      };
      return [
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, index, Integer(0)), Binary(IrBinaryOp.Greater, Integer(size), Binary(IrBinaryOp.Subtract, new IrArrayLength(bytes), index))),
          new IrBlock([ThrowIndex()]), null),
        new IrDeclare(pattern, new IrConst(IrType.I64, 0)),
        new IrDeclare(step, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(step), Integer(size)), new IrBlock([
          new IrAssign(pattern, Binary(IrBinaryOp.Or, Binary(IrBinaryOp.ShiftLeft, Local(pattern), Integer(8)), octet)),
          Increment(step)
        ])),
        new IrReturn(result)
      ];
    });

  /// <summary>The <paramref name="size"/> bytes of a value written into a <c>ByteArray</c> from an index on, in the order the flag gives.</summary>
  private string BytesStore(IrType value, int size) => this.Helper($"bytes store {value}", IrType.Void,
    [new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("index", IrType.I32), new IrLocal("little", IrType.Bool), new IrLocal("value", value)], parameters => {
      var (bytes, index, little, stored) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]));
      if (size == 1)
        return [new IrStore(bytes, index, stored)];

      var pattern = new IrLocal("pattern", IrType.I64);
      var step = new IrLocal("step", IrType.I32);
      IrExpr bits = value.Kind switch {
        IrTypeKind.F32 => new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I32, [stored])),
        IrTypeKind.F64 => new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [stored]),
        IrTypeKind.I64 => stored,
        _ => new IrConvert(IrType.I64, stored)
      };
      var at = Binary(IrBinaryOp.Add, index, new IrConditional(little, Local(step), Binary(IrBinaryOp.Subtract, Integer(size - 1), Local(step))));
      var octet = new IrConvert(IrType.I8, Binary(IrBinaryOp.ShiftRightLogical, Local(pattern), Binary(IrBinaryOp.Multiply, Local(step), Integer(8))));
      return [
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, index, Integer(0)), Binary(IrBinaryOp.Greater, Integer(size), Binary(IrBinaryOp.Subtract, new IrArrayLength(bytes), index))),
          new IrBlock([ThrowIndex()]), null),
        new IrDeclare(pattern, bits),
        new IrDeclare(step, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(step), Integer(size)), new IrBlock([
          new IrStore(bytes, at, octet),
          Increment(step)
        ]))
      ];
    });

  /// <summary>
  /// <c>get(dst, offset, length)</c> and <c>put(src, offset, length)</c>: the range checked against the
  /// array, then against what remains, then copied and the position moved past it.
  /// </summary>
  private string BufferBulk(bool put, KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper(put ? "java buffer put bytes" : "java buffer get bytes", type,
      [new IrLocal("buffer", type), new IrLocal("array", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)], parameters => {
        var (buffer, array, offset, length) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]));
        var step = new IrLocal("step", IrType.I32);
        var inBuffer = Binary(IrBinaryOp.Add, this.BufferPosition(buffer), Local(step));
        var inArray = Binary(IrBinaryOp.Add, offset, Local(step));
        var copy = put
          ? new IrStore(this.BufferBytes(buffer), inBuffer, new IrArrayLoad(array, inArray))
          : new IrStore(array, inArray, new IrArrayLoad(this.BufferBytes(buffer), inBuffer));
        return [
          new IrIf(OutsideRange(offset, length, new IrArrayLength(array)), new IrBlock([ThrowIndex()]), null),
          new IrIf(Binary(IrBinaryOp.Greater, length, Binary(IrBinaryOp.Subtract, this.BufferLimit(buffer), this.BufferPosition(buffer))), new IrBlock([ThrowBufferEnd()]), null),
          new IrDeclare(step, Integer(0)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(step), length), new IrBlock([copy, Increment(step)])),
          this.SetPosition(buffer, Binary(IrBinaryOp.Add, this.BufferPosition(buffer), length)),
          new IrReturn(buffer)
        ];
      });
  }

  /// <summary><c>toString()</c> of a buffer: <c>java.nio.HeapByteBuffer[pos=0 lim=8 cap=8]</c>, <c>DirectByteBuffer</c> for one <c>allocateDirect</c> made.</summary>
  private string BufferText(KNode at) {
    var type = this.ByteBufferType(at);
    return this.Helper("java buffer text", IrType.String, [new IrLocal("buffer", type)], parameters => {
      var buffer = Local(parameters[0]);
      return [new IrReturn(Concat(
        new IrConditional(this.BufferDirect(buffer), new IrStrConst("java.nio.DirectByteBuffer[pos="), new IrStrConst("java.nio.HeapByteBuffer[pos=")),
        Decimal(this.BufferPosition(buffer)), new IrStrConst(" lim="), Decimal(this.BufferLimit(buffer)), new IrStrConst(" cap="), Decimal(new IrArrayLength(this.BufferBytes(buffer))), new IrStrConst("]")))];
    });
  }

  #endregion

}
