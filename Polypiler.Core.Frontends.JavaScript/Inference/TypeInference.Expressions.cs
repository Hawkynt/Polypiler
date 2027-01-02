using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>How a binary operator is computed, which its operand types decide.</summary>
internal enum Plan {

  /// <summary>The operator is not defined on the operands, or an operand has no type.</summary>
  Invalid,

  /// <summary>A bitwise operator or a shift: <c>ToInt32</c> of both operands, an <c>int32</c> result.</summary>
  Bitwise,

  /// <summary><c>&gt;&gt;&gt;</c>: <c>ToUint32</c> of the left operand, a <c>uint32</c> result.</summary>
  ShiftLogical,

  /// <summary><c>+</c> or <c>-</c> of two 32-bit integers under a coercion: the wrapping operation of the IR.</summary>
  WrapAdd,

  /// <summary><c>/</c> or <c>%</c> of two integers of one 32-bit type under a coercion: the division of the IR, which traps.</summary>
  IntegerDivide,

  /// <summary>Double arithmetic.</summary>
  Float,

  /// <summary>A comparison of two values of one integer type, or of two truth values.</summary>
  Compare,

  /// <summary>A comparison of two doubles.</summary>
  CompareFloat,

  /// <summary>
  /// A <c>BigInt</c> operator: directly under <c>BigInt.asIntN(64, …)</c> or <c>asUintN</c> computed
  /// modulo 2^64, anywhere else on arbitrary-precision integers.
  /// </summary>
  Big,

  /// <summary>A shift under a wrapper that needs the value of its operand: of the operand's type, or of an arbitrary-precision integer, then cut.</summary>
  BigShiftRight,

  /// <summary><c>/</c> or <c>%</c> under a wrapper: of two bounded <c>BigInt</c>s of one type, or of arbitrary-precision integers, then cut.</summary>
  BigDivide,

  /// <summary><c>**</c> of two <c>BigInt</c>s (#2443): of arbitrary-precision integers, then cut under a wrapper; a negative exponent raises a <c>RangeError</c>.</summary>
  BigPower,

  /// <summary><c>**</c> of two numbers: ECMA-262's exponentiation of doubles, which is <c>Math.pow</c>.</summary>
  Power,

  /// <summary>Two strings joined.</summary>
  Concat,

  /// <summary>Two strings compared by code unit.</summary>
  CompareString,

  /// <summary><c>===</c> or <c>!==</c> of references to objects of one class, or of one and <c>null</c>: identity.</summary>
  Identity,

  /// <summary>An operator on a variant, or on values of kinds no typed operator takes: a call of a helper of JavaScript's semantics table (#1593).</summary>
  Dynamic,

  /// <summary>
  /// An arithmetic or bitwise operator on a <c>BigInt</c> and a Number (#2755): both operands are evaluated, then a <c>TypeError</c> is
  /// thrown, as ECMA-262 §13.15.3 ApplyStringOrNumericBinaryOperator throws where the types of the two numerics differ. The result is
  /// never made: its type is that of a place nothing reaches, so that an operand still on its way to its type decides nothing.
  /// </summary>
  Mixed,

  /// <summary>
  /// <c>===</c> or <c>!==</c> of a value that is a BigInt or a Number (#3015) and one of either kind: the tag of the union says which it
  /// holds, and a member of the other operand's kind compares as that kind compares, one of the other kind is never strictly equal.
  /// </summary>
  UnionIdentity,

  /// <summary>
  /// An operator on a value that is a BigInt or a Number, with a branch per member (#4394): a comparison by the mathematical values, or an
  /// operator on two such values, which computes where both hold one kind and throws node's TypeError where they do not.
  /// </summary>
  UnionTags

}

/// <summary>How an operator is computed and what it yields.</summary>
/// <param name="Plan">How.</param>
/// <param name="Result">The type of the value.</param>
/// <param name="Operand">The IR type the operands are computed in, where the plan has one.</param>
internal readonly record struct Operation(Plan Plan, JsType Result, IrType? Operand = null);

internal sealed partial class TypeInference {

  /// <summary>
  /// How many <c>+</c> and <c>-</c> may stand inside one another under one coercion and still be
  /// computed modulo 2^32: the exact value of such a tree of 32-bit integers stays below 2^53, so
  /// that JavaScript's doubles compute it exactly and the coercion of it is the wrapped sum.
  /// </summary>
  public const int ExactSumDepth = 20;

  private static readonly JsType _i64 = JsType.Of(IrType.I64);
  private static readonly JsType _u64 = JsType.Of(IrType.U64);

  /// <summary>The typed arrays and the type of their elements.</summary>
  public static IReadOnlyDictionary<string, IrType> TypedArrays { get; } = new Dictionary<string, IrType> {
    ["Int8Array"] = IrType.I8,
    ["Uint8Array"] = IrType.U8,
    ["Int16Array"] = IrType.I16,
    ["Uint16Array"] = IrType.U16,
    ["Int32Array"] = IrType.I32,
    ["Uint32Array"] = IrType.U32,
    ["Float32Array"] = IrType.F32,
    ["Float64Array"] = IrType.F64,
    ["BigInt64Array"] = IrType.I64,
    ["BigUint64Array"] = IrType.U64
  };

  /// <summary>
  /// The type of an expression where the given coercion is applied to it. Under a coercion only the
  /// value modulo 2^32 or 2^64 matters, which is what lets <c>+</c> and <c>-</c> be integer operations.
  /// </summary>
  public JsType Of(Node node, Coercion coercion = Coercion.None) {
    // An operand that is a BigInt or a Number is, to the operator, of the other operand's kind (#3015).
    if (this._parts.TryGetValue((this._scope, node), out var part))
      return part;

    // A copy of a function shares its nodes with the function, so a type is known per function.
    // A value read from a place of stated integers is the integer it is: only the place takes whole doubles (#1416).
    if (!this._known.TryGetValue((this._scope, node, coercion), out var type))
      this._known[(this._scope, node, coercion)] = type = this.Compute(node, coercion).Read;

    return type;
  }

  private JsType Compute(Node node, Coercion coercion) {
    if (this.StringType(node) is { } text)
      return text;
    if (this.NumberTextType(node) is { } converted)
      return converted;

    if (this.KeyedType(node) is { } keyed)
      return keyed;

    if (this.Inherited(node) is { } inherited)
      return inherited;

    switch (node) {
      // An element of the Array spread into the parameters of a call (#2507).
      case SpreadElement spread:
        return this.Of(spread.Argument) is { Kind: JsKind.Array, Element: { } spreadOne } ? spreadOne : JsType.Unknown;
      case NumericLiteral literal:
        return JsType.Literal(literal.Value);
      case BigIntLiteral literal:
        return JsType.BigLiteral(literal.Value);
      case BooleanLiteral:
        return JsType.Boolean;
      case Identifier identifier:
        return this._scope!.Bindings.GetValueOrDefault(identifier) switch {
          Variable variable => this._narrowed.GetValueOrDefault(variable) ?? variable.Type,
          ModuleConstant constant => constant.Type,
          _ => identifier.Name == "undefined" ? JsType.UndefinedValue
            : this._scope.FunctionValues.TryGetValue(identifier, out var function) ? JsType.Function(function.Shape)
            : JavaScriptFloatApi.FindConstant(identifier.Name) is { } global ? JsType.Literal(global.Value) : JsType.Unknown
        };
      case ChainExpression chain:
        // a?.b is undefined where a is null or undefined.
        var chained = this.Of(chain.Expression);
        return chained.Kind is JsKind.Unknown or JsKind.Conflict ? chained : JsType.Join(chained, JsType.UndefinedValue);
      case UpdateExpression step:
        var stepped = this.Of(step.Argument);
        // A postfix step of an element yields the element from before; a prefix one the Number one away from it, which a typed
        // array then wraps as it stores (#2679).
        return step.Argument is not Identifier ? (step.Prefix && stepped.Kind == JsKind.Number ? JsType.F64 : stepped)
          : stepped.Kind is JsKind.Number or JsKind.BigInt || stepped.IsBigOrNumber ? Stepped(stepped) : JsType.Unknown;
      case UnaryExpression unary:
        return this.Unary(unary, coercion);
      case LogicalExpression logical:
        if (logical.Operator == Operator.NullishCoalescing) {
          // The left value where it is present, the right one where it is absent.
          var present = this.Of(logical.Left);
          if (present.Kind == JsKind.Null)
            return this.Of(logical.Right);

          if (!present.IsAbsent && present.Kind is not (JsKind.Object or JsKind.Array))
            return present;

          var coalesced = JsType.Join(present.Present, this.Of(logical.Right));
          return coalesced.Kind == JsKind.Conflict ? JsType.Unknown : coalesced;
        }

        // Values of two kinds are no value of the IR: the expression has no type, and the lowering says why.
        // a || b is a only where a counts as true, which an absent value never does (#1370).
        if (this.Leftmost(logical) is { } leftmost)
          return leftmost;

        var left = this.Of(logical.Left);
        var joined = JsType.Join(logical.Operator == Operator.LogicalOr && left.Kind != JsKind.Null ? left.Present : left, this.Of(logical.Right));
        return joined is { Kind: JsKind.Conflict, IsDynamic: false } ? JsType.Unknown : joined;
      case BinaryExpression binary:
        return this.Decide(binary.Operator, binary.Left, binary.Right, coercion).Result;
      case ConditionalExpression when this._scope!.Chosen(node) is { } chosen:
        return this.Of(chosen);
      case ConditionalExpression choice:
        // The branch that reads what the test proves present reads it present (#1409).
        var proven = this.PresentBranch(choice);
        // A value only ever absent so far - a result before its returns are typed - has no present value yet (#3002).
        JsType Branch(Node branch) => branch == proven ? this.Of(branch) is { Kind: JsKind.Null } ? JsType.Unknown : this.Of(branch).Present : this.Of(branch);
        var either = this.Narrowed(choice, Branch);
        return either is { Kind: JsKind.Conflict, IsDynamic: false, IsBigOrNumber: false } ? JsType.Unknown : either;
      case ThisExpression:
        return this._scope!.Candidate.ThisClass is { } owner ? JsType.Object(owner) : JsType.Unknown;
      case ArrowFunctionExpression or FunctionExpression or FunctionDeclaration when this._scope!.Nested.TryGetValue(node, out var nested):
        return JsType.Function(nested.Shape);
      case NullLiteral:
        return JsType.Null;
      // The link of a chain of null hands on null, not what its variable holds (#3711).
      case AssignmentExpression when this._scope!.NullLinks.Contains(node):
        return JsType.Null;
      case AssignmentExpression { Left: Identifier target }:
        // An assignment inside an expression yields the variable as it leaves it (#1994).
        return this.Of(target);
      // A store of an element or a field yields its right-hand side, which a chain of stores hands on (ECMA-262 §13.15.2, #2424).
      case AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression } stored:
        return this.Of(stored.Right);
      case SequenceExpression sequence:
        return this.Of(sequence.Expressions[^1], coercion);
      case NewExpression creation when this.Names.ClassNamed(creation.Callee) is { } created:
        return JsType.Object(created);
      case MemberExpression member when this._scope!.Bindings.GetValueOrDefault(member) is Variable field:
        return field.Type;
      // A static getter is what it returns (#2494).
      case MemberExpression member when this.Names.StaticGetter(member) is { } getter:
        return this.ModelOf(getter).Result;
      case MemberExpression held when this._scope!.FunctionValues.TryGetValue(held, out var property):
        return JsType.Function(property.Shape);
      // A field an int32 copy reads bounded, which its guard tests (#3405).
      case MemberExpression bounded when IsBounded(this._scope!, bounded):
        return JsType.Integer(0, JavaScriptFrontend.Bound);
      // A field of this a test proved present reads present behind it (#2995).
      case MemberExpression { Computed: false } member when this.Of(member.Object).Class is { } holder:
        var fieldType = this.MemberType(holder, member);
        return member.Object is ThisExpression && Binder.KeyOf(member) is { } own && holder.Field(own) is not null ? this.PresentRead(this._scope!, member, fieldType) ?? fieldType : fieldType;
      case MemberExpression member when this.Names.Library(member) is { } library:
        // A constant of the library is typed as the literal of its value would be.
        return JavaScriptFloatApi.FindConstant(library) is { } value ? JsType.Literal(value.Value) : JsType.Unknown;
      case MemberExpression { Computed: false, Object: Identifier enumerated, Property: Identifier { Name: var label } } when this._scope!.Bindings.GetValueOrDefault(enumerated) is EnumObject named:
        // A member of a frozen object of records is an object of its class (#1371).
        if (named.Record is { Frozen: { } members } record)
          return members.ContainsKey(label) ? JsType.Object(record) : JsType.Unknown;

        // A member of an enum object is the literal of its value, which stays the enum's while only members join it.
        return named.Type?.Member(label) is { } found ? JsType.Member(named.Type, found.Value) : JsType.Unknown;
      case MemberExpression { Computed: false, Property: Identifier { Name: var key } } member when this.Of(member.Object).Shape is { } shape:
        return shape.TypeOf(key) ?? JsType.Unknown;
      // o[key] of the key of a loop over Object.keys(o) is any of its fields: the type every one of them has (#1373).
      case MemberExpression { Computed: true, Property: Identifier } keyedMember when this._scope!.Bindings.GetValueOrDefault(keyedMember.Property) is Variable { KeysOf: not null }:
        var keyedType = this.Of(keyedMember.Object);
        var fields = KeyLoop.KeysOf(keyedType)?.Select(key => keyedType.Class?.Field(key)?.Variable.Type ?? keyedType.Shape?.TypeOf(key) ?? JsType.Unknown).ToList() ?? [];
        var any = fields.Count == 0 ? JsType.Unknown : fields.Aggregate(JsType.Join);
        return any.Kind == JsKind.Conflict ? JsType.Unknown : any;
      // A computed read of a table of strings is the string at the key, undefined where the table has none (#2825).
      case MemberExpression { Computed: true } looked when this.IsTable(looked.Object) && this.Of(looked.Object) is { Kind: JsKind.Map, Element: { } entry }:
        return JsType.Join(entry, JsType.UndefinedValue);
      // o[key] of a string key that is no constant over an object of a class: any of its fields, or undefined (#2955).
      case MemberExpression { Computed: true } named when this.KeyedField(named) is { } field:
        return field;
      case MemberExpression member:
        var array = this.Of(member.Object);
        if (array.Kind != JsKind.Array)
          return JsType.Unknown;

        if (!member.Computed)
          return member.Property is Identifier { Name: "length" } ? JsType.I32 : JsType.Unknown;

        // An element of an Array a helper stores another kind into is a string still where nothing has stored one yet (#4159).
        if (array.Element!.IsDynamic && this.StillStrings(member))
          return JsType.String;

        // A binary32 element is read as the double it is, one of a list only absent values reach as the optional double it holds.
        return array.Element!.Float == 32 ? JsType.F64 : array is { IsGrowable: true, Element.Kind: JsKind.Null } ? JsType.Join(JsType.F64, array.Element) : array.Element;
      case CallExpression call:
        return this.Call(call);
      case AwaitExpression awaited:
        return this.AwaitedType(awaited);
      case NewExpression creation:
        return creation.Callee is Identifier { Name: var name } constructor && !this._scope!.Bindings.ContainsKey(constructor)
          ? TypedArrays.TryGetValue(name, out var element) ? JsType.ArrayOf(JsType.Of(element), false)
            : name == "Array" ? JsType.ArrayOf(JsType.Unknown, true)
            // The bytes of an ArrayBuffer only a DataView reads and writes (#2530).
            : name == "ArrayBuffer" ? JsType.ArrayOf(JsType.Of(IrType.U8), false)
            : JsType.Unknown
          : JsType.Unknown;
      case ArrayExpression literal:
        // A spread array adds its elements (#1328).
        return JsType.ArrayOf(literal.Elements.Aggregate(JsType.Unknown, (type, element) => element switch {
          null => type,
          SpreadElement spread => this.Of(spread.Argument) is { Kind: JsKind.Array, Element: { } spreadElement } ? JsType.Join(type, spreadElement) : type,
          _ => JsType.Join(type, this.Of(element))
        }), true);
      case ObjectExpression literal:
        return this.StringTable(literal) ? JsType.MapOf(JsType.String, JsType.String) : this.Record(literal);
      default:
        return JsType.Unknown;
    }
  }

  private JsType Unary(UnaryExpression unary, Coercion coercion) {
    switch (unary.Operator) {
      case Operator.LogicalNot:
        return JsType.Boolean;
      case Operator.Void:
        return JsType.UndefinedValue;
      case Operator.TypeOf:
        return JsType.String;
      case Operator.BitwiseNot:
        // ~ of what may still be a BigInt waits for it, as a binary operator does (#2677).
        return this.IsBig(unary.Argument, coercion) ? Wide(coercion) ?? JsType.UnboundedBigInt
          : this.Of(unary.Argument).MayBeBig ? JsType.DynamicBig
          : this.Waits(unary.Argument, this.Of(unary.Argument)) ? JsType.Unknown : JsType.I32;
      case Operator.UnaryNegation when unary.Argument is NumericLiteral literal:
        return JsType.Literal(-literal.Value);
      case Operator.UnaryNegation when unary.Argument is BigIntLiteral literal:
        return JsType.BigLiteral(-literal.Value);
      case Operator.UnaryNegation:
        if (this.IsBig(unary.Argument, coercion))
          return Wide(coercion) ?? JsType.UnboundedBigInt;

        // The negative of a variant that may hold a BigInt is a variant: a BigInt of one, a Number of anything else (#4184).
        if (this.Of(unary.Argument).MayBeBig)
          return JsType.DynamicBig;

        if (Word(coercion) is { } word && Depth(unary) <= ExactSumDepth && this.Of(unary.Argument, Modulo(coercion)).IsWord)
          return word;

        return this.Of(unary.Argument).IsVariantable ? JsType.F64 : JsType.Unknown;
      case Operator.UnaryPlus:
        var operand = this.Of(unary.Argument);
        return operand.Kind == JsKind.Number ? operand : operand.IsVariantable ? JsType.F64 : JsType.Unknown;
      default:
        return JsType.Unknown;
    }
  }

  private JsType Call(CallExpression call) {
    if (this.CallbackType(call) is { } callback)
      return callback;

    if (this.ListCall(call) is { } listed)
      return listed;

    var builtin = this.Names.Builtin(call);
    if (this.IntegerCall(call, builtin) is { } integer)
      return integer;

    switch (builtin) {
      case "Math.imul" or "Math.clz32":
        return JsType.I32;
      // A random number and the milliseconds of performance.now are doubles; those of Date.now whole ones, never a NaN (#2574).
      case "Math.random" or "performance.now":
        return JsType.F64;
      // getRandomValues gives back the array it fills (#2687).
      case "crypto.getRandomValues" when call.Arguments.Count == 1:
        return this.Of(call.Arguments[0]);
      case "Date.now":
        return JsType.Whole(0, (System.Int128)1 << 53, false);
      case "Array.isArray" or "ArrayBuffer.isView":
        return JsType.Boolean;
      // Object.freeze yields the Array it is handed; Array.from of an array or a list a new Array of its elements.
      case "Object.freeze" when call.Arguments is [not SpreadElement and var frozen] && this.Of(frozen) is { Kind: JsKind.Array, IsPlain: true } array:
        return array;
      // So does it the object of a class it is handed (#2879).
      case "Object.freeze" when call.Arguments is [not SpreadElement and var frozen] && this.Of(frozen) is { Kind: JsKind.Object, Class: not null } instance:
        return instance;
      case "Array.from" when call.Arguments is [not SpreadElement and var source] && this.Of(source) is { Kind: JsKind.Array } from:
        // The copy of a stated T[] is as stated as it is, as its slice is (#1374).
        return from.IsGrowable ? JsType.ListOf(from.Element!) : from.IsStated ? JsType.ArrayOf(from.Element!, true).AsStated() : JsType.ArrayOf(from.Element!, true);
      // Uint8Array.from of an array is a new typed array of its elements, as new Uint8Array of it is (#2515).
      case { } typedFrom when typedFrom.EndsWith(".from", System.StringComparison.Ordinal) && TypedArrays.TryGetValue(typedFrom[..^5], out var typedElement):
        return JsType.ArrayOf(JsType.Of(typedElement), false);
      case "Math.fround":
        return JsType.F32;
      // Math.min, max and abs of whole doubles and integers are whole doubles (#1416).
      case "Math.min" or "Math.max" or "Math.abs" when this.WholeCall(builtin, call) is { } whole:
        return whole;
      // A number rounded to an integer is a whole double of no bound, which % of a literal bounds (#1413).
      case "Math.trunc" or "Math.floor" or "Math.ceil" or "Math.round" when call.Arguments is [var rounded] && this.Of(rounded).Kind == JsKind.Number:
        return this.Quotient(rounded) ?? JsType.Whole(System.Int128.MinValue, System.Int128.MaxValue);
      case "Math.trunc" or "Math.floor" or "Math.ceil" or "Math.round" or "Math.abs" or "Math.sign" or "Math.sqrt" or "Math.min" or "Math.max":
        return JsType.F64;
      case "BigInt.asUintN":
        return _u64;
      case "BigInt.asIntN":
        return _i64;
      // BigInt of a 32-bit integer is a 64-bit one, of any other number, a double, one of no bound, and of a BigInt that BigInt.
      case "BigInt":
        return call.Arguments is not [var number] ? _i64 : this.Of(number) switch {
          { Kind: JsKind.BigInt } big => big,
          // Of a string, the integer it spells: of a literal that literal, of any other text one of no bound (#2489).
          { Kind: JsKind.String, IsAbsent: false } => number is StringLiteral { Value: var text } && Lowering.BigIntOf(text) is { } spelled ? JsType.BigLiteral(spelled) : JsType.UnboundedBigInt,
          // Of the counter of a loop up from a non-negative start, a 64-bit integer of no sign, as BigInt(r) of a round (#2850).
          { Kind: JsKind.Number, IsWord: true } word when this.CountedFrom(number) is { } low => JsType.BigWhole(low, word.High),
          { Kind: JsKind.Number, IsWord: false } => JsType.UnboundedBigInt,
          _ => _i64
        };
      case { } library when JavaScriptFloatApi.Find(library) is { } member:
        return JsType.Of(member.Result);
      // A view of a typed array or of a view, and the copy of a part of one (#1325).
      case null when call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: "subarray" or "slice" } method } member
        && this.Of(member.Object) is { Kind: JsKind.Array, IsPlain: false } source:
        // The copy of a stated T[] nothing has decided yet is as undecided as it is (#1374).
        return method.Name == "subarray" ? JsType.ViewOf(source.Element!) : source.IsStated ? JsType.ArrayOf(source.Element!, false).AsStated() : JsType.ArrayOf(source.Element!, false);
      // fill yields the array it fills: an Array whose length never changes holds the value as well.
      case null when call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: "fill" } } member
        && this.Of(member.Object) is { Kind: JsKind.Array, IsGrowable: false, IsView: false } filled && call.Arguments.Count > 0:
        return filled.IsPlain ? JsType.ArrayOf(JsType.Join(filled.Element!, this.Of(call.Arguments[0])), true) : filled;
      // The keys of an object, which only its shape gives (#1373).
      case null when KeyLoop.Keys(call) is not null:
        return JsType.ArrayOf(JsType.String, true);
      // The copy of an Array whose length never changes, and the Array of two or more of them joined. The copy of a place that holds an
      // Array and a typed array is a new one of the kind it holds, so it holds both as well (#2344).
      case null when call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: "slice" } } member
        && this.Of(member.Object) is { Kind: JsKind.Array, IsPlain: true, IsGrowable: false, IsView: false } copied:
        return copied.IsMixed ? JsType.MixedArrayOf(copied) : JsType.ArrayOf(copied.Element!, true);
      // A list joined, or joined to, is a new Array of the elements as well (#2410). An array JSDoc states as T[] that nothing
      // has decided is an Array there too (#2665): concat would append a typed array as one element, of no type T[] holds.
      // So is a receiver JSDoc states as T[] (#2849): concat is no method of a typed array, which the stated array therefore is not.
      case null when call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: "concat" } } member
        && this.Of(member.Object) is { Kind: JsKind.Array, IsView: false } first && (first.IsPlain || first.IsStated):
        return call.Arguments.Select(argument => this.Of(argument)).Aggregate(JsType.ArrayOf(first.Element!, true), (joined, next) => joined.Kind == JsKind.Array && next is { Kind: JsKind.Array, IsView: false } && (next.IsPlain || next.IsStated)
          ? JsType.ArrayOf(JsType.Join(joined.Element!, next.Element!), true) : JsType.Unknown);
      // A field of the object is the function value it holds, which hides a method of the same key (#1408).
      case null when call.Callee is MemberExpression { Computed: false } invoked && this.Of(invoked.Object).Class is { } owner && (Binder.KeyOf(invoked) is not { } field || owner.Field(field) is null):
        return Binder.KeyOf(invoked) is { } key && this.MethodOf(owner, key) is { } called ? this.ResultOf(this.ModelOf(called)) : JsType.Unknown;
      case null when this.Names.Callee(call.Callee) is { } callee:
        var model = this.ModelOf(callee);
        return this.Specialised(model, call) ?? this.ResultOf(model);
      case null when this.Of(call.Callee) is { Kind: JsKind.Function } function:
        return function.Callable!.Members.Select(member => this.ResultOf(this.ModelOf(member))).Aggregate(JsType.Join);
      default:
        return JsType.Unknown;
    }
  }

  /// <summary>The 32-bit integer a coercion yields, or <see langword="null"/>.</summary>
  public static JsType? Word(Coercion coercion) => coercion switch {
    Coercion.Int32 or Coercion.Modulo32 => JsType.I32,
    Coercion.Uint32 or Coercion.ModuloU32 => JsType.U32,
    _ => null
  };

  /// <summary>The coercion the operands of a wrapped sum stand under: only their value modulo 2^32 matters, but nothing converts them.</summary>
  public static Coercion Modulo(Coercion coercion) => coercion is Coercion.Int32 or Coercion.Modulo32 ? Coercion.Modulo32 : Coercion.ModuloU32;

  /// <summary>The 64-bit integer a wrapper yields, or <see langword="null"/>.</summary>
  public static JsType? Wide(Coercion coercion) => coercion switch {
    Coercion.Int64 => _i64,
    Coercion.Uint64 => _u64,
    _ => null
  };

  /// <summary>Whether an operand makes its operator a <c>BigInt</c> operator: it is one, or the operator stands under a wrapper.</summary>
  private bool IsBig(Node operand, Coercion coercion) => Wide(coercion) is not null || this.Of(operand).Kind == JsKind.BigInt;

  /// <summary>How many <c>+</c>, <c>-</c> and negations stand inside one another at an expression.</summary>
  private static int Depth(Node node) => node switch {
    BinaryExpression { Operator: Operator.Addition or Operator.Subtraction } sum => 1 + System.Math.Max(Depth(sum.Left), Depth(sum.Right)),
    UnaryExpression { Operator: Operator.UnaryNegation } negation => 1 + Depth(negation.Argument),
    _ => 0
  };

  /// <summary>The 32-bit type that holds the values of both integers, or <see langword="null"/>.</summary>
  private static IrType? Unify(JsType left, JsType right, IrType signed, IrType unsigned) {
    var kind = signed.IsLong ? JsKind.BigInt : JsKind.Number;
    if (left.Kind != kind || right.Kind != kind || left.Float != 0 || right.Float != 0 || left.IsUnbounded || right.IsUnbounded)
      return null;

    return left.Within(signed) && right.Within(signed) ? signed : left.Within(unsigned) && right.Within(unsigned) ? unsigned : null;
  }

  /// <summary>
  /// Decides how a binary operator is computed on two operands where a coercion is applied to its
  /// value. An operand that is a variant, and two values of kinds no typed operator takes, such as
  /// <c>true + 1</c>, are computed by JavaScript's semantics table (#1593).
  /// </summary>
  /// <summary>
  /// Whether an operand no value has reached yet may still be a BigInt (#2677): a parameter JSDoc states as a BigInt of any magnitude, or a
  /// call of a function of the file, whose result its own operands decide.
  /// </summary>
  private bool Waits(Node operand, JsType type)
    => type.Kind == JsKind.Unknown && (operand is CallExpression call && this.Names.Callee(call.Callee) is not null
      || operand is Identifier && this._scope?.Bindings.GetValueOrDefault(operand) is Variable { IsParameter: true } parameter && JavaScriptFrontend.IsStatedBigInt(parameter));

  /// <summary>
  /// The member an operator takes of an operand that is a BigInt or a Number (#3015): the one of the kind of the other operand. A value that
  /// holds the other member throws node's TypeError of a BigInt beside a Number there, as JavaScript throws it.
  /// </summary>
  private readonly Dictionary<(FunctionModel?, Node), JsType> _parts = [];

  /// <summary>The member of a BigInt or a Number an operator takes of an operand (<see cref="_parts"/>), or <see langword="null"/> where it takes the whole value.</summary>
  public JsType? PartAt(Node node) => this.IsHeldAsMember(node) ? null : this._parts.GetValueOrDefault((this._scope, node));

  /// <summary>The type of an operand before an operator takes a member of it: a BigInt or a Number as both (#3015).</summary>
  public JsType Whole(Node node) {
    var key = (this._scope, node);
    if (this.IsHeldAsMember(node) || !this._parts.Remove(key, out var part))
      return this.Of(node);

    try {
      return this.Of(node);
    } finally {
      this._parts[key] = part;
    }
  }

  /// <summary>
  /// Decides an operator on an operand that is a BigInt or a Number (#3015): <c>===</c> and <c>!==</c> ask its tag, as a comparison and an
  /// operator on two such operands do (#4394); any other operator takes the member of the other operand's kind;
  /// <see langword="null"/> where neither is one.
  /// </summary>
  private Operation? DecideUnion(Operator op, Node left, Node right) {
    var (a, b) = (this.Whole(left), this.Whole(right));
    if (!a.IsBigOrNumber && !b.IsBigOrNumber)
      return null;

    // The member an earlier round took, while the other operand was of one kind still, is taken no more.
    this._parts.Remove((this._scope, left));
    this._parts.Remove((this._scope, right));
    if (this.DecideByTag(op, left, a, right, b) is { } tags)
      return tags;

    if (op is Operator.StrictEquality or Operator.StrictInequality)
      return (a.IsBigOrNumber ? b : a).Kind is JsKind.BigInt or JsKind.Number ? new(Plan.UnionIdentity, JsType.Boolean, IrType.Bool) : new(Plan.Invalid, JsType.Boolean);

    var (union, node, other) = a.IsBigOrNumber ? (a, left, b) : (b, right, a);
    if (union.PartLike(other) is not { } part)
      return other.Kind == JsKind.Unknown ? new(Plan.Invalid, JsType.Unknown) : null;

    this._parts[(this._scope, node)] = part;
    return null;
  }

  public Operation Decide(Operator op, Node left, Node right, Coercion coercion) {
    if (this.DecideUnion(op, left, right) is { } union)
      return union;

    var (a, b) = (this.Of(left), this.Of(right));
    // Text joined to anything is text, a variant as well.
    if (this.DecideString(op, left, right) is { Plan: not Plan.Invalid } text)
      return text;

    if ((a.IsDynamic || b.IsDynamic) && DecideDynamic(op, a, b) is { } variant)
      return variant;

    // A parameter JSDoc states as a BigInt that no call has reached yet may still be one, as a helper's parameter is before its calls
    // are seen, and so may the result of a call whose function has not decided it yet: an operator BigInts have as well waits for them,
    // rather than make the result a Number for good (#2677). Any other operand no value has reached is a Number, as a field the operator
    // itself computes is - this.count = (this.count | 0) + 1.
    if ((this.Waits(left, a) || this.Waits(right, b)) && op is Operator.Addition or Operator.Subtraction or Operator.Multiplication
        or Operator.Division or Operator.Remainder or Operator.Exponentiation or Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd
        or Operator.LeftShift or Operator.RightShift)
      return new(Plan.Invalid, JsType.Unknown);

    var typed = this.DecideTyped(op, left, right, coercion);
    return typed.Plan == Plan.Invalid && DecideDynamic(op, a, b) is { } dynamic ? dynamic : typed;
  }

  /// <summary>An operator on two values a variant holds, as the helpers of JavaScript's table compute it; <see langword="null"/> for one they do not.</summary>
  private static Operation? DecideDynamic(Operator op, JsType left, JsType right) {
    if (!left.IsHeld || !right.IsHeld)
      return null;

    // A BigInt beside a value of a type keeps the rules of the typed operators; beside a variant the table decides (#4184), and the
    // arithmetic and bitwise operators give a variant, which holds the BigInt two BigInts make.
    var big = left.MayHoldBig || right.MayHoldBig;
    if (big && !left.IsDynamic && !right.IsDynamic)
      return null;

    return op switch {
      Operator.Addition => new(Plan.Dynamic, big ? JsType.DynamicBig : JsType.Dynamic, IrType.Variant),
      Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder or Operator.Exponentiation
        or Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift when big => new(Plan.Dynamic, JsType.DynamicBig, IrType.Variant),
      Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder or Operator.Exponentiation => new(Plan.Dynamic, JsType.F64, IrType.F64),
      Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift => new(Plan.Dynamic, JsType.I32, IrType.I32),
      Operator.UnsignedRightShift => new(Plan.Dynamic, JsType.U32, IrType.U32),
      Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
        or Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual => new(Plan.Dynamic, JsType.Boolean, IrType.Bool),
      _ => null
    };
  }

  private Operation DecideTyped(Operator op, Node left, Node right, Coercion coercion) {
    if (this.DecideString(op, left, right) is { } text)
      return text;

    if (this.IsBig(left, coercion) || this.Of(right).Kind == JsKind.BigInt)
      return this.DecideBig(op, left, right, coercion);

    switch (op) {
      case Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift:
        var first = this.Of(left, Coercion.Int32);
        var second = this.Of(right, Coercion.Int32);
        return IsNumber(first) && IsNumber(second) ? new(Plan.Bitwise, Masked(op, first, second), IrType.I32) : new(Plan.Invalid, JsType.I32);
      case Operator.UnsignedRightShift:
        var shifted = this.Of(left, Coercion.Uint32);
        return IsNumber(shifted) && IsNumber(this.Of(right, Coercion.Int32)) ? new(Plan.ShiftLogical, Unsigned(shifted, right), IrType.U32) : new(Plan.Invalid, JsType.U32);
      case Operator.Addition or Operator.Subtraction when Word(coercion) is { } word:
        if (System.Math.Max(Depth(left), Depth(right)) < ExactSumDepth && this.Of(left, Modulo(coercion)).IsWord && this.Of(right, Modulo(coercion)).IsWord)
          return new(Plan.WrapAdd, word, word.Ir);

        break;
      case Operator.Division or Operator.Remainder when coercion is Coercion.Int32 or Coercion.Uint32:
        if (Unify(this.Of(left), this.Of(right), IrType.I32, IrType.U32) is { } unified)
          return new(Plan.IntegerDivide, Word(coercion)!, unified);

        break;
    }

    var (a, b) = (this.Of(left), this.Of(right));
    switch (op) {
      // The remainder of two integers that are never negative is an integer below the divisor, of the type that holds both (#1375).
      case Operator.Remainder when a.Low >= 0 && b.Low >= 0 && Unify(a, b, IrType.I32, IrType.U32) is { } unsigned:
        return new(Plan.IntegerDivide, JsType.Of(unsigned), unsigned);
      case Operator.Addition or Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder:
        return a.Kind == JsKind.Number && b.Kind == JsKind.Number ? new(Plan.Float, WholeResult(op, this.Counted(left, a), this.Counted(right, b), right) ?? JsType.F64, IrType.F64) : new(Plan.Invalid, JsType.Unknown);
      case Operator.Exponentiation:
        return a.Kind == JsKind.Number && b.Kind == JsKind.Number ? new(Plan.Power, JsType.F64, IrType.F64) : new(Plan.Invalid, JsType.Unknown);
      case Operator.StrictEquality or Operator.StrictInequality when a.Kind is JsKind.Object or JsKind.Null && b.Kind is JsKind.Object or JsKind.Null:
        return JsType.Join(a, b).Kind == JsKind.Conflict || a.Kind == b.Kind && a.Kind == JsKind.Null ? new(Plan.Invalid, JsType.Boolean) : new(Plan.Identity, JsType.Boolean);
      // Two Arrays are equal only where they are one Array (ECMA-262 §7.2.14, §7.2.15), of one representation; a view is no reference (#2421).
      case Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
        when a is { Kind: JsKind.Array, IsView: false, IsAbsent: false, Ir: { } shared } && b is { Kind: JsKind.Array, IsView: false, IsAbsent: false } && b.Ir == shared:
        return new(Plan.Identity, JsType.Boolean);
      case Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality when a.Kind == JsKind.Boolean && b.Kind == JsKind.Boolean:
        return new(Plan.Compare, JsType.Boolean, IrType.Bool);
      // Two values of one enum - members, and literals that are members - are compared as the enum.
      case Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality when JsType.Join(a, b).Enum is { } named:
        return new(Plan.Compare, JsType.Boolean, named.Type);
      case Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
        or Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual:
        if (Unify(a, b, IrType.I32, IrType.U32) is { } compared)
          return new(Plan.Compare, JsType.Boolean, compared);

        return a.Kind == JsKind.Number && b.Kind == JsKind.Number ? new(Plan.CompareFloat, JsType.Boolean, IrType.F64) : new(Plan.Invalid, JsType.Boolean);
      default:
        return new(Plan.Invalid, JsType.Unknown);
    }
  }

  private static bool IsNumber(JsType type) => type.Kind is JsKind.Number or JsKind.Unknown;

  /// <summary>
  /// The type of <c>x &gt;&gt;&gt; 0</c>: an integer that is never negative is itself, as ToUint32 leaves it (#2608); any other
  /// value, or a shift by anything but 0, is a 32-bit unsigned integer.
  /// </summary>
  private static JsType Unsigned(JsType shifted, Node count)
    => count is NumericLiteral { Value: 0 } && shifted.IsInteger && shifted.Low >= 0 && shifted.Within(IrType.U32) ? shifted : JsType.U32;

  /// <summary>
  /// The result of a call of a small function of the file at this call (#2608): one whose body only returns bitwise operators
  /// of its parameters and integer literals - <c>OpCodes.Xor32(a, b)</c>, <c>return (a ^ b) &gt;&gt;&gt; 0</c> - yields at
  /// this call what those operators yield of the arguments given, as the same expression written in place would: <c>Xor32</c> of
  /// two bytes is a byte. A call whose arguments are no integers, or a function of any other body, yields its result.
  /// </summary>
  private JsType? Specialised(FunctionModel model, CallExpression call) {
    if (model.Candidate.Function.Body is not FunctionBody { Body: [ReturnStatement { Argument: { } returned }] } || call.Arguments.Count != model.Parameters.Count || call.Arguments.Any(argument => argument is SpreadElement)
        || model.Parameters.Exists(parameter => parameter.Default is not null || parameter.Computed is not null)
        || this.ResultOf(model) is not { Kind: JsKind.Number, IsInteger: true, Ir: { } general } result)
      return null;

    JsType? Range(Expression expression) => expression switch {
      NumericLiteral { Value: var value } when value == System.Math.Truncate(value) && System.Math.Abs(value) <= int.MaxValue => JsType.Literal(value),
      Identifier name when model.Bindings.GetValueOrDefault(name) is Variable { IsParameter: true } parameter
        && this.Of(call.Arguments[model.Parameters.IndexOf(parameter)]) is { Kind: JsKind.Number, IsInteger: true } given => given,
      BinaryExpression { Operator: Operator.UnsignedRightShift } shift when Range(shift.Left) is { } value && Range(shift.Right) is not null
        => Unsigned(value, shift.Right),
      BinaryExpression { Operator: Operator.BitwiseOr or Operator.BitwiseXor or Operator.BitwiseAnd or Operator.LeftShift or Operator.RightShift } bitwise
        when Range(bitwise.Left) is { } first && Range(bitwise.Right) is { } second => Masked(bitwise.Operator, first, second),
      _ => null
    };
    return Range(returned) is { IsInteger: true } narrowed && narrowed.Within(general) && narrowed != result ? narrowed : null;
  }

  /// <summary>
  /// The type of a bitwise result. <c>&amp;</c> with an operand that is never negative yields at most
  /// that operand; <c>|</c> and <c>^</c> of two 8- or 16-bit operands stay in 8 or 16 bits.
  /// </summary>
  private static JsType Masked(Operator op, JsType left, JsType right) {
    bool Small(JsType type, IrType holder) => type.IsInteger && type.Low >= 0 && type.Within(holder);
    switch (op) {
      case Operator.BitwiseAnd:
        foreach (var holder in new[] { IrType.U8, IrType.U16 })
          if (Small(left, holder) || Small(right, holder))
            return JsType.Of(holder);

        break;
      case Operator.BitwiseOr or Operator.BitwiseXor:
        foreach (var holder in new[] { IrType.U8, IrType.U16 })
          if (Small(left, holder) && Small(right, holder))
            return JsType.Of(holder);

        break;
    }

    return JsType.I32;
  }

  /// <summary>The type of <c>a &amp; b</c> where an operand is a <c>BigInt</c> no smaller than 0 with a 64-bit bound: from 0 to the smaller such bound; <see langword="null"/> where neither is one.</summary>
  private static JsType? Masked(JsType left, JsType right) {
    static System.Int128? Bound(JsType type) => type is { Kind: JsKind.BigInt, IsUnbounded: false, IsAbsent: false } && type.Low >= 0 ? type.High : null;
    var (one, other) = (Bound(left), Bound(right));
    return one is null && other is null ? null : JsType.BigWhole(0, System.Int128.Min(one ?? other!.Value, other ?? one!.Value));
  }

  /// <summary>
  /// A <c>BigInt</c> operator. Directly under <c>BigInt.asIntN(64, …)</c> or <c>asUintN</c> the
  /// operators that are the same modulo 2^64 - <c>+ - * &amp; | ^</c> and <c>&lt;&lt;</c> by a literal -
  /// are 64-bit operations; <c>&gt;&gt;</c>, <c>/</c>, <c>%</c> and any other shift need the values of
  /// their operands, computed in their bounded type or exactly, and cut after. Anywhere else the operator is one of arbitrary-precision
  /// integers, <see cref="IrType.BigInt"/>, as JavaScript computes it.
  /// </summary>
  /// <summary>
  /// Whether an operator throws a TypeError of a BigInt and a Number for certain: one operand is a BigInt, present, and the other a
  /// numeric literal, which no inference makes a Number that may be a BigInt after all, or the values decide the kinds of both
  /// (<see cref="MixesByValue"/>, #4387). Any other mix stays refused.
  /// </summary>
  private bool Mixes(Operator op, Node left, JsType leftType, Node right, JsType rightType)
    => IsArithmetic(op) && (this.MixesByValue(left, leftType, right, rightType) || leftType is { Kind: JsKind.BigInt, IsAbsent: false } && IsNumberLiteral(right) || rightType is { Kind: JsKind.BigInt, IsAbsent: false } && IsNumberLiteral(left));

  /// <summary>Whether a name reads a stated 64-bit integer that is a BigInt only because nothing decided it (#2755).</summary>
  private bool Defaulted(Node node)
    => node is Identifier name && this._scope?.Bindings.GetValueOrDefault(name) is Variable variable && this._defaultedLongs.Contains(variable);

  private static bool IsNumberLiteral(Node node)
    => node is NumericLiteral or UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral };

  private Operation DecideBig(Operator op, Node left, Node right, Coercion coercion) {
    var wide = Wide(coercion);
    var count = right is BigIntLiteral { Value: var places } && places >= 0 && places <= 63;

    // A BigInt that may be absent, tested against null or undefined, is a truth value, as a Number is: the test of presence (#2850).
    if (op is Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
        && (this.Of(left).Kind == JsKind.Null || this.Of(right).Kind == JsKind.Null))
      return new(Plan.Invalid, JsType.Boolean);

    // A BigInt compares with a Number by their mathematical values (ECMA-262 §7.2.13 and §7.2.14), and an integer is one (#4387).
    if (op is Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual or Operator.Equality or Operator.Inequality
        && (this.Of(left), this.Of(right)) is ( { Kind: JsKind.BigInt, IsAbsent: false }, { Kind: JsKind.Number, IsAbsent: false, IsExactInteger: true }) or ( { Kind: JsKind.Number, IsAbsent: false, IsExactInteger: true }, { Kind: JsKind.BigInt, IsAbsent: false })
        && !this.Defaulted(left) && !this.Defaulted(right))
      return new(Plan.Compare, JsType.Boolean, IrType.BigInt);

    // A BigInt and a number do not mix: JavaScript throws a TypeError, and there is nothing to compute.
    if (this.Of(left).Kind is not (JsKind.BigInt or JsKind.Unknown) || this.Of(right).Kind is not (JsKind.BigInt or JsKind.Unknown))
      return new(Mixes(op, left, this.Of(left), right, this.Of(right)) && !this.Defaulted(left) && !this.Defaulted(right) ? Plan.Mixed : Plan.Invalid, JsType.Unknown);

    switch (op) {
      case Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
        or Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual:
        if (Unify(this.Of(left), this.Of(right), IrType.I64, IrType.U64) is { } compared)
          return new(Plan.Compare, JsType.Boolean, compared);

        // Integers of which one has no bound compare as arbitrary-precision integers.
        return new(Plan.Compare, JsType.Boolean, IrType.BigInt);
      // x & m of a BigInt m between 0 and 2^64 - 1 is between 0 and m, whatever x is (#2651): ECMA-262 §6.1.6.2.20 ands the two's
      // complements, so the bits above m's are 0, and the low 64 bits of x, which a wrap into the 64-bit type keeps, are all it needs.
      case Operator.BitwiseAnd when wide is null && Masked(this.Of(left), this.Of(right)) is { } masked:
        return new(Plan.Big, masked, masked.Ir!);
      case Operator.Addition or Operator.Subtraction or Operator.Multiplication or Operator.BitwiseAnd or Operator.BitwiseOr or Operator.BitwiseXor:
        return new(Plan.Big, wide ?? JsType.UnboundedBigInt, wide?.Ir ?? IrType.BigInt);
      // Without a wrapper a shift is one of arbitrary-precision integers: no bit is lost.
      case Operator.LeftShift or Operator.RightShift when wide is null:
        return new(Plan.Big, JsType.UnboundedBigInt, IrType.BigInt);
      case Operator.LeftShift when count:
        return new(Plan.Big, wide!, wide!.Ir);
      // A shift by any other count needs the value of its operand: computed exactly, then cut (#2383).
      case Operator.RightShift when count && this.Of(left) is { Kind: JsKind.BigInt, Ir: { IsBigInt: false } shifted }:
        return new(Plan.BigShiftRight, wide!, shifted);
      case Operator.LeftShift or Operator.RightShift:
        return new(Plan.BigShiftRight, wide!, IrType.BigInt);
      // BigInt::exponentiate (ECMA-262 §6.1.6.2.3): exact, so under a wrapper computed exactly and cut.
      case Operator.Exponentiation:
        return new(Plan.BigPower, wide ?? JsType.UnboundedBigInt, IrType.BigInt);
      case Operator.Division or Operator.Remainder:
        return wide is null ? new(Plan.Big, JsType.UnboundedBigInt, IrType.BigInt)
          : new(Plan.BigDivide, wide, Unify(this.Of(left), this.Of(right), IrType.I64, IrType.U64) ?? IrType.BigInt);
      default:
        return new(Plan.Invalid, JsType.Unknown);
    }
  }

}
