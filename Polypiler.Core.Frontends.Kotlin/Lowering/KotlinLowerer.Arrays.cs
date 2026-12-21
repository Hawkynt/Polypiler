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
    return type.IsStorable ? type : throw Refuse(KotlinFrontend.Type, at, $"an Array of {Spelled(element)} is outside the imported subset");
  }

  /// <summary>The type of the value an array's initializer ends with, found by lowering it for nothing else.</summary>
  private IrType InitializedType(KLambda initializer)
    => this.Probe(() => this.Scoped(() => {
      var index = this.NewLocal("index", IrType.I32);
      return this.Initialized(initializer, index, null, []).Type;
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

    var value = this.Expression(last, element);
    return element is null ? this.Value(value) : this.Coerce(value, element, last);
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
}
