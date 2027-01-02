using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Kotlin's <c>Array&lt;T&gt;</c> (#2568): <c>arrayOf</c>, <c>emptyArray</c>, <c>arrayOfNulls</c> and
/// <c>Array(n) { i -&gt; value }</c> of any element type of the subset: arrays of arrays, of objects, of
/// enums, of strings and of references that may be null.
/// </summary>
internal sealed partial class KotlinLowerer {
  /// <summary>A construction of an <c>Array&lt;T&gt;</c>; <see langword="null"/> for any other function.</summary>
  private IrExpr? ArrayCall(string name, KCall call, IrType? expected) {
    switch (name) {
      case "arrayOf" when call.Trailing is null:
      case "emptyArray" when call.Trailing is null && call.Arguments.Count == 0: {
        var (values, element) = this.Elements(call.Arguments, this.ElementWanted(call, expected, IrTypeKind.Array));
        var type = this.Arrayed(element ?? throw this.Unknown(call, "array"), call);
        return new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, values);
      }
      case "arrayOfNulls" when call.Trailing is null && call.Arguments.Count == 1: {
        var element = call.TypeArguments is [{ } written] ? this.TypeOf(written with { Nullable = true }) : this.ElementWanted(call, expected, IrTypeKind.Array);
        var type = this.Arrayed(element ?? throw this.Unknown(call, "array"), call);
        return new IrNewArray(type, this.Coerce(this.Expression(call.Arguments[0], IrType.I32), IrType.I32, call.Arguments[0]));
      }
      case "Array" when call.Arguments.Count == 1 && call.Trailing is { } initializer: {
        var length = this.Coerce(this.Expression(call.Arguments[0], IrType.I32), IrType.I32, call.Arguments[0]);
        var element = this.ElementWanted(call, expected, IrTypeKind.Array) ?? this.InitializedType(initializer);
        return this.Filled(this.Arrayed(element, call), length, initializer);
      }
      default:
        return null;
    }
  }

  /// <summary>An array of the element type, refused where the IR holds no such array.</summary>
  private IrType Arrayed(IrType element, KNode at) {
    var type = IrType.Array(element);
    return type.IsStorable ? type : throw Refuse(KotlinFrontend.Type, at, $"an Array of {this.Spelled(element)} is outside the imported subset");
  }

  /// <summary>The type of the value an array's initializer ends with, found by lowering it for nothing else.</summary>
  /// <remarks>
  /// The statements of the initializer go to a list of their own with what they leave pending, never with what the
  /// expression around left pending: flushed there, it would be lost to the expression and to the probe's count.
  /// </remarks>
  private IrType InitializedType(KLambda initializer)
    => this.Probe(() => this.Scoped(() => {
      var saved = this._pending.ToList();
      this._pending.Clear();
      try {
        var index = this.NewLocal("index", IrType.I32);
        return this.Initialized(initializer, index, null, []).Type;
      } finally {
        this._pending.Clear();
        this._pending.AddRange(saved);
      }
    }));

  /// <summary>
  /// One element of an array's initializer: the parameter bound to the index, the statements before the
  /// last into the body, and the value of the last, of the element type where it is known.
  /// </summary>
  private IrExpr Initialized(KLambda initializer, IrLocal index, IrType? element, List<IrStmt> body) {
    if (initializer.Parameters.Count > 1)
      throw Refuse(KotlinFrontend.Function, initializer, "the initializer of an array takes one parameter, the index");

    // The local may be named apart from another initializer's: the scope takes the Kotlin name.
    var name = initializer.Parameters.Count == 1 ? initializer.Parameters[0].Name : "it";
    var parameter = this.NewLocal(name, IrType.I32);
    this.Scope.Add(name, new Variable(parameter, false));
    body.Add(new IrDeclare(parameter, new IrLocalRef(index)));
    foreach (var statement in initializer.Body.Take(initializer.Body.Count - 1))
      this.Statement(statement, body);

    if (initializer.Body.LastOrDefault() is not KExpressionStatement { Expression: var last })
      throw Refuse(KotlinFrontend.Function, initializer, "the initializer of an array ends with the element's value");

    // An if, when or try whose branches hold statements: each branch assigns the element's value (#2709).
    if (Branching(last) && (element ?? this.BranchType(last)) is { } branchType) {
      var target = this.NewLocal("element", branchType);
      body.Add(new IrDeclare(target, null));
      this.Assigned(last, target, body);
      return new IrLocalRef(target);
    }

    var value = this.Expression(last, element);
    // A variable is the value kotlinc proved it holds; any other expression keeps its type, as in a lambda (#4087, #4785).
    return element is not null ? this.Coerce(value, element, last) : last is KName ? this.Value(value) : value;
  }

  /// <summary>
  /// <c>IntArray(n) { i -&gt; value }</c> and <c>Array(n) { i -&gt; value }</c>: every element's value in
  /// index order, before the statement the array is used in: the array is created and stored into, one
  /// of strings filled as a list and copied to an array. The array is a temporary.
  /// </summary>
  private IrExpr Filled(IrType arrayType, IrExpr length, KLambda initializer) {
    var element = arrayType.Element!;
    // No array of strings is created without its elements, which no string could be: a list is filled.
    var referenced = element.IsString;
    var count = this.Once(length, "count");
    var store = referenced ? this.NewLocal("list", IrType.List(element)) : this.NewLocal("array", arrayType);
    this._pending.Add(new IrDeclare(store, referenced ? new IrCollection(IrCollectionOp.ListNew, store.Type, []) : new IrNewArray(arrayType, count)));
    var index = this.NewLocal("index", IrType.I32);
    this._pending.Add(new IrDeclare(index, new IrConst(IrType.I32, 0)));
    var statements = this.Scoped(() => {
      var body = new List<IrStmt>();
      var saved = this._pending.ToList();
      this._pending.Clear();
      var value = this.Initialized(initializer, index, element, body);
      this.Flush(body);
      body.Add(referenced
        ? new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(store), value]))
        : new IrStore(new IrLocalRef(store), new IrLocalRef(index), value));
      this._pending.AddRange(saved);
      return body;
    });
    this._pending.Add(new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), count), new IrBlock(statements),
      new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))])));
    return referenced ? this.Copy(new IrCollection(IrCollectionOp.ListCopyToArray, arrayType, [new IrLocalRef(store)]), "array") : new IrLocalRef(store);
  }

  /// <summary>
  /// <c>List(n) { i -&gt; value }</c> and <c>MutableList(n) { … }</c> (#4291): a new list of the initializer's value
  /// for each index in order, before the statement the list is used in; a negative size throws
  /// <c>IllegalArgumentException</c> as the JDK's <c>ArrayList(n)</c> does, <c>Illegal Capacity: -1</c>.
  /// </summary>
  private IrExpr FilledList(IrType element, IrExpr length, KLambda initializer, KNode at) {
    var type = this.Checked(IrType.List(element), at);
    // The size through a function of the module that checks it, so that a constant one leaves no unreachable code.
    var capacity = this.Helper("list capacity", IrType.I32, [new IrLocal("size", IrType.I32)], parameters => [
      new IrIf(new IrBinary(IrBinaryOp.Less, Local(parameters[0]), Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException,
        Concat(new IrStrConst("Illegal Capacity: "), Decimal(Local(parameters[0])))))]), null),
      new IrReturn(Local(parameters[0]))
    ]);
    var count = this.Once(new IrCall(capacity, IrType.I32, [length]), "count");
    var list = this.NewLocal("list", type);
    this._pending.Add(new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])));
    var index = this.NewLocal("index", IrType.I32);
    this._pending.Add(new IrDeclare(index, Integer(0)));
    var statements = this.Scoped(() => {
      var body = new List<IrStmt>();
      var saved = this._pending.ToList();
      this._pending.Clear();
      var value = this.Initialized(initializer, index, element, body);
      if (this.IsChar(value))
        this.RequireChars(initializer, "a list");

      this.Flush(body);
      body.Add(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), value])));
      this._pending.AddRange(saved);
      return body;
    });
    this._pending.Add(new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), count), new IrBlock(statements),
      new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), Integer(1)))])));
    return new IrLocalRef(list);
  }

  /// <summary>
  /// The members of an array (#2582), as kotlin.collections defines them on the JVM: emptiness, copies
  /// of the whole, of a length and of a range, <c>copyInto</c>, <c>reverse</c>, the elements at an index
  /// or the first and last, the largest, the smallest and the sum of numbers, <c>toList</c> and
  /// <c>contentEquals</c>.
  /// </summary>
  private IrExpr ArrayMethod(string name, IrExpr receiver, KCall call) {
    var type = receiver.Type;
    var element = type.Element!;
    var arguments = call.Arguments;
    var isChar = this.IsCharArray(receiver);
    // An array of numbers or characters, whose copies the IR creates as they are.
    var numbers = element.IsInteger || element.IsFloat;
    IrExpr Int(int index) => this.Coerce(this.Expression(arguments[index], IrType.I32), IrType.I32, arguments[index]);
    IrExpr Size(IrExpr array) => new IrArrayLength(array);
    IrExpr Held(IrExpr value) => isChar ? this.Char(value) : value;
    IrExpr Outside(IrExpr array, IrExpr index)
      => new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, index, Integer(0)), new IrBinary(IrBinaryOp.GreaterOrEqual, index, Size(array)));
    switch (name, arguments.Count) {
      case ("fill", 1):
        return new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [receiver, this.Coerce(this.Expression(arguments[0], element), element, arguments[0])]);
      case ("isEmpty" or "isNotEmpty", 0):
        return new IrBinary(name == "isEmpty" ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Size(receiver), Integer(0));
      case ("get", 1):
        return Held(new IrArrayLoad(receiver, Int(0)));
      case ("copyOf", 0) when numbers: {
        var array = this.Once(receiver, "array");
        return new IrCall(this.ArrayCopyOf(type), type, [array, Size(array)]);
      }
      case ("copyOf", 1) when numbers:
        return new IrCall(this.ArrayCopyOf(type), type, [receiver, Int(0)]);
      case ("copyOfRange", 2) when numbers:
        return new IrCall(this.ArrayCopyOfRange(type), type, [receiver, Int(0), Int(1)]);
      case ("copyInto", >= 1 and <= 4) when numbers:
        return this.CopyInto(receiver, call);
      case ("reverse", 0) when call.Trailing is null:
        return this.ArrayReverse(receiver);
      case ("getOrNull", 1) when element.IsOptionalUnderlying: {
        var array = this.Once(receiver, "array");
        var index = this.Once(Int(0), "index");
        return Held(new IrConditional(Outside(array, index), new IrNone(IrType.Optional(element)), new IrSome(new IrArrayLoad(array, index))));
      }
      case ("getOrElse", 1) when LambdaOf(call) is { } lambda: {
        var array = this.Once(receiver, "array");
        var index = this.Once(Int(0), "index");
        var saved = this._pending.ToList();
        this._pending.Clear();
        var fallback = new List<IrStmt>();
        var produced = this.Inline(lambda, "getOrElse", [index], element, fallback)!;
        var result = this.NewLocal("element", element);
        List<IrStmt> statements = [
          new IrDeclare(result, null),
          new IrIf(Outside(array, index), new IrBlock([.. fallback, new IrAssign(result, Local(produced))]), new IrBlock([new IrAssign(result, new IrArrayLoad(array, index))]))
        ];
        this.Restore(saved, statements);
        return Held(Local(result));
      }
      case ("first" or "last", 0) when call.Trailing is null: {
        var array = this.Once(receiver, "array");
        IrExpr at = name == "first" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Size(array), Integer(1));
        return Held(new IrConditional(new IrBinary(IrBinaryOp.Equal, Size(array), Integer(0)),
          new IrThrowExpression(element, this.NewException(IrExceptionClass.KeyNotFoundException, "Array is empty.")), new IrArrayLoad(array, at)));
      }
      case ("firstOrNull" or "lastOrNull", 0) when call.Trailing is null: {
        var result = Nullable(element, call);
        var array = this.Once(receiver, "array");
        IrExpr at = name == "firstOrNull" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Size(array), Integer(1));
        return Held(new IrConditional(new IrBinary(IrBinaryOp.Equal, Size(array), Integer(0)), new IrNone(result), AsNullable(new IrArrayLoad(array, at), result)));
      }
      case ("contentHashCode", 0) when element.IsFloat && call.Trailing is null:
        return new IrCall(this.ArrayContentHash(type), IrType.I32, [receiver]);
      case ("single", 0) when call.Trailing is null: {
        var array = this.Once(receiver, "array");
        return Held(new IrConditional(new IrBinary(IrBinaryOp.Equal, Size(array), Integer(1)), new IrArrayLoad(array, Integer(0)),
          new IrConditional(new IrBinary(IrBinaryOp.Equal, Size(array), Integer(0)),
            new IrThrowExpression(element, this.NewException(IrExceptionClass.KeyNotFoundException, "Array is empty.")),
            new IrThrowExpression(element, this.NewException(IrExceptionClass.ArgumentException, "Array has more than one element.")))));
      }
      case ("singleOrNull", 0) when call.Trailing is null && element.IsOptionalUnderlying: {
        var array = this.Once(receiver, "array");
        return Held(new IrConditional(new IrBinary(IrBinaryOp.Equal, Size(array), Integer(1)), new IrSome(new IrArrayLoad(array, Integer(0))), new IrNone(IrType.Optional(element))));
      }
      case ("maxOrNull" or "minOrNull", 0) when element.IsInteger && !isChar:
        return new IrCall(this.ArrayExtreme(type, name == "maxOrNull"), IrType.Optional(element), [receiver]);
      case ("sum", 0) when element.IsInteger && !isChar || element.IsFloat:
        return this.ArraySum(receiver);
      case ("toList", 0):
        return new IrCollection(IrCollectionOp.ListFromArray, IrType.List(element), [receiver]);
      case ("contentEquals", 1) when this.Expression(arguments[0], type) is var other && other.Type == type:
        return new IrCall(this.ArrayContentEquals(type), IrType.Bool, [receiver, other]);
      case ("toString", 1) when element == IrType.I8:
        return this.DecodedIn(receiver, arguments[0]);
      case ("decodeToString", 0) when element == IrType.I8:
        return this.Decoded(receiver, Charset.Utf8);
      default:
        throw Refuse(KotlinFrontend.Memory, call, $"the member '{name}' of {this.An(type)} is outside the imported subset");
    }
  }

  /// <summary>
  /// <c>source.copyInto(destination, destinationOffset, startIndex, endIndex)</c>, positional or named,
  /// the last three with Kotlin's defaults: the range copied as <c>System.arraycopy</c> copies it, an
  /// index outside either array throwing before anything is copied; the value is the destination.
  /// </summary>
  private IrExpr CopyInto(IrExpr receiver, KCall call) {
    string[] names = ["destination", "destinationOffset", "startIndex", "endIndex"];
    var bound = new KExpression?[names.Length];
    var position = 0;
    foreach (var argument in call.Arguments) {
      var at = argument is KNamedArgument named ? System.Array.IndexOf(names, named.Name) : position++;
      if (at < 0 || bound[at] is not null)
        throw Refuse(KotlinFrontend.Function, argument, argument is KNamedArgument other ? $"copyInto has no second argument or none named '{other.Name}'" : "copyInto takes four arguments");

      bound[at] = argument is KNamedArgument { Value: var value } ? value : argument;
    }

    if (bound[0] is not { } target)
      throw Refuse(KotlinFrontend.Function, call, "copyInto needs its destination");

    var source = this.Once(receiver, "source");
    var destination = this.Once(this.Expression(target, receiver.Type), "destination");
    if (destination.Type != receiver.Type)
      throw Refuse(KotlinFrontend.Memory, target, $"copyInto of {this.An(receiver)} into {this.An(destination)}");

    IrExpr Int(KExpression? argument, IrExpr otherwise) => argument is null ? otherwise : this.Coerce(this.Expression(argument, IrType.I32), IrType.I32, argument);
    var offset = Int(bound[1], Integer(0));
    var start = this.Once(Int(bound[2], Integer(0)), "start");
    var end = Int(bound[3], new IrArrayLength(source));
    this._pending.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, start, destination, offset, new IrBinary(IrBinaryOp.Subtract, end, start)])));
    return destination;
  }

  /// <summary>
  /// <c>a.reverse()</c> of an array (#4380): the elements swapped towards the middle, in the array
  /// itself, so an alias of it and a function given it see the new order; an empty or a one-element
  /// array keeps its order. It gives no value, as Kotlin's does not.
  /// </summary>
  private IrExpr ArrayReverse(IrExpr receiver) {
    var type = receiver.Type;
    var name = this.Helper($"reverse {type}", IrType.Void, [new IrLocal("array", type)], parameters => {
      var array = Local(parameters[0]);
      var (low, high) = (new IrLocal("low", IrType.I32), new IrLocal("high", IrType.I32));
      var held = new IrLocal("held", type.Element!);
      return [
        new IrDeclare(low, Integer(0)),
        new IrDeclare(high, new IrBinary(IrBinaryOp.Subtract, new IrArrayLength(array), Integer(1))),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(low), Local(high)),
          new IrBlock([
            new IrDeclare(held, new IrArrayLoad(array, Local(low))),
            new IrStore(array, Local(low), new IrArrayLoad(array, Local(high))),
            new IrStore(array, Local(high), Local(held))
          ]),
          new IrBlock([
            new IrAssign(low, new IrBinary(IrBinaryOp.Add, Local(low), Integer(1))),
            new IrAssign(high, new IrBinary(IrBinaryOp.Subtract, Local(high), Integer(1)))
          ]))
      ];
    });
    return new IrCall(name, IrType.Void, [this.Once(receiver, "array")]);
  }

  /// <summary>
  /// The function of <c>a + b</c> of two primitive arrays: a new array of both lengths, a copied to its start and b after it,
  /// in bulk where the IR copies the elements so (numbers) and one by one otherwise (truth values).
  /// </summary>
  private string ArrayPlus(IrType type) => this.Helper($"plus {type}", type, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
    var (a, b) = (Local(parameters[0]), Local(parameters[1]));
    var joined = new IrLocal("joined", type);
    var bulk = type.Element!.IsNumeric;
    IrStmt CopyInto(IrExpr source, IrExpr at, string name) {
      if (bulk)
        return new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [source, Integer(0), Local(joined), at, new IrArrayLength(source)]));

      var index = new IrLocal(name, IrType.I32);
      return new IrBlock([
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(source)),
          new IrBlock([new IrStore(Local(joined), new IrBinary(IrBinaryOp.Add, at, Local(index)), new IrArrayLoad(source, Local(index)))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))]))
      ]);
    }

    return [
      new IrDeclare(joined, new IrNewArray(type, new IrBinary(IrBinaryOp.Add, new IrArrayLength(a), new IrArrayLength(b)))),
      CopyInto(a, Integer(0), "first"),
      CopyInto(b, new IrArrayLength(a), "second"),
      new IrReturn(Local(joined))
    ];
  });

  /// <summary>The function of <c>copyOf(length)</c>: a new array of the length, the elements that fit copied, the rest zero.</summary>
  private string ArrayCopyOf(IrType type) => this.Helper($"copyOf {type}", type, [new IrLocal("array", type), new IrLocal("length", IrType.I32)], parameters => {
    var (array, length) = (Local(parameters[0]), Local(parameters[1]));
    var copy = new IrLocal("copy", type);
    var size = new IrArrayLength(array);
    return [
      new IrDeclare(copy, new IrNewArray(type, length)),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [array, Integer(0), Local(copy), Integer(0),
        new IrConditional(new IrBinary(IrBinaryOp.Less, length, size), length, size)])),
      new IrReturn(Local(copy))
    ];
  });

  /// <summary>
  /// The function of <c>copyOfRange(from, to)</c>: <c>IllegalArgumentException</c> where the range is
  /// reversed, <c>IndexOutOfBoundsException</c> where it ends past the array or starts before it.
  /// </summary>
  private string ArrayCopyOfRange(IrType type) => this.Helper($"copyOfRange {type}", type,
    [new IrLocal("array", type), new IrLocal("from", IrType.I32), new IrLocal("to", IrType.I32)], parameters => {
      var (array, from, to) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      var copy = new IrLocal("copy", type);
      var size = new IrArrayLength(array);
      return [
        new IrIf(new IrBinary(IrBinaryOp.Greater, from, to), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException,
          Concat(Decimal(from), Concat(new IrStrConst(" > "), Decimal(to)))))]), null),
        new IrIf(new IrBinary(IrBinaryOp.Greater, to, size), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException,
          Concat(new IrStrConst("toIndex ("), Concat(Decimal(to), Concat(new IrStrConst(") is greater than size ("), Concat(Decimal(size), new IrStrConst(").")))))))]), null),
        new IrDeclare(copy, new IrNewArray(type, new IrBinary(IrBinaryOp.Subtract, to, from))),
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [array, from, Local(copy), Integer(0), new IrBinary(IrBinaryOp.Subtract, to, from)])),
        new IrReturn(Local(copy))
      ];
    });

  /// <summary>The function of <c>maxOrNull()</c> or <c>minOrNull()</c> of integers: null for an empty array.</summary>
  private string ArrayExtreme(IrType type, bool largest) {
    var element = type.Element!;
    var result = IrType.Optional(element);
    return this.Helper($"{(largest ? "max" : "min")}OrNull {type}", result, [new IrLocal("array", type)], parameters => {
      var array = Local(parameters[0]);
      var (best, index) = (new IrLocal("best", element), new IrLocal("index", IrType.I32));
      return [
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrArrayLength(array), Integer(0)), new IrBlock([new IrReturn(new IrNone(result))]), null),
        new IrDeclare(best, new IrArrayLoad(array, Integer(0))),
        new IrDeclare(index, Integer(1)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(array)),
          new IrBlock([new IrIf(new IrBinary(largest ? IrBinaryOp.Greater : IrBinaryOp.Less, new IrArrayLoad(array, Local(index)), Local(best)),
            new IrBlock([new IrAssign(best, new IrArrayLoad(array, Local(index)))]), null)]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(new IrSome(Local(best)))
      ];
    });
  }

  /// <summary>
  /// <c>sum()</c> of an array of numbers, added in order: an <c>Int</c> for arrays of <c>Byte</c>,
  /// <c>Short</c> and <c>Int</c>, which wraps, the element type otherwise.
  /// </summary>
  private IrExpr ArraySum(IrExpr receiver) {
    var type = receiver.Type;
    var element = type.Element!;
    var result = element.IsInteger && element.Bits < 32 ? IrType.I32 : element;
    var name = this.Helper($"sum {type}", result, [new IrLocal("array", type)], parameters => {
      var array = Local(parameters[0]);
      var (sum, index) = (new IrLocal("sum", result), new IrLocal("index", IrType.I32));
      IrExpr value = new IrArrayLoad(array, Local(index));
      if (value.Type != result)
        value = new IrConvert(result, value);
      return [
        new IrDeclare(sum, new IrConst(result, 0)),
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(array)),
          new IrBlock([new IrAssign(sum, new IrBinary(IrBinaryOp.Add, Local(sum), value))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(Local(sum))
      ];
    });
    return new IrCall(name, result, [receiver]);
  }

  /// <summary>
  /// The function of <c>contentHashCode()</c> of a <c>FloatArray</c> or a <c>DoubleArray</c>, <c>java.util.Arrays.hashCode</c>
  /// (#3514): 1, then <c>31 * h</c> plus the JVM's hash of each element, wrapping in <c>Int</c>.
  /// </summary>
  private string ArrayContentHash(IrType type) => this.Helper($"contentHashCode {type}", IrType.I32, [new IrLocal("array", type)], parameters => {
    var array = Local(parameters[0]);
    var (hash, index) = (new IrLocal("hash", IrType.I32), new IrLocal("index", IrType.I32));
    var element = this.FloatHash(new IrArrayLoad(array, Local(index)));
    return [
      new IrDeclare(hash, Integer(1)),
      new IrDeclare(index, Integer(0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(array)),
        new IrBlock([new IrAssign(hash, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, Local(hash), Integer(31)), element))]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
      new IrReturn(Local(hash))
    ];
  });

  /// <summary>
  /// The function of <c>sum()</c> of a list or a set (#4310): its elements added in their order, in <c>Int</c> for
  /// <c>Byte</c> and <c>Short</c> elements as Kotlin sums them, otherwise in the element type; 0 for none.
  /// </summary>
  private IrExpr CollectionSum(IrExpr receiver) {
    var type = receiver.Type;
    var element = type.Element!;
    var result = element.IsInteger && element.Bits < 32 ? IrType.I32 : element;
    var name = this.Helper($"sum {type}", result, [new IrLocal("collection", type)], parameters => {
      var (sum, item) = (new IrLocal("sum", result), new IrLocal("element", element));
      IrExpr value = Local(item);
      if (value.Type != result)
        value = new IrConvert(result, value);
      return [
        new IrDeclare(sum, new IrConst(result, 0)),
        new IrForEachCollection(Local(parameters[0]), EnumerationMode.Checked, item, null, new IrBlock([new IrAssign(sum, new IrBinary(IrBinaryOp.Add, Local(sum), value))])),
        new IrReturn(Local(sum))
      ];
    });
    return new IrCall(name, result, [receiver]);
  }

  /// <summary>The function of <c>contentEquals</c>: the same length and every element equal as Kotlin's equals says.</summary>
  private string ArrayContentEquals(IrType type) => this.Helper($"contentEquals {type}", IrType.Bool, [new IrLocal("a", type), new IrLocal("b", type)], parameters => {
    var (a, b) = (Local(parameters[0]), Local(parameters[1]));
    var index = new IrLocal("index", IrType.I32);
    IrStmt False() => new IrReturn(new IrConst(IrType.Bool, 0));
    return [
      new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrArrayLength(a), new IrArrayLength(b)), new IrBlock([False()]), null),
      new IrDeclare(index, Integer(0)),
      new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), new IrArrayLength(a)),
        new IrBlock([new IrIf(Not(this.Same(new IrArrayLoad(a, Local(index)), new IrArrayLoad(b, Local(index)), type.Element!)), new IrBlock([False()]), null)]),
        new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
      new IrReturn(new IrConst(IrType.Bool, 1))
    ];
  });
}
