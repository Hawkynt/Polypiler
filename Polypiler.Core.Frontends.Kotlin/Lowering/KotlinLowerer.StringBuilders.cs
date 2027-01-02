using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>StringBuilder</c> and <c>buildString { … }</c> (#3395): a class of the module that holds the text built so far,
/// shared by reference as the JVM's builder is, its members functions of the module that index by UTF-16 code unit.
/// <c>append</c> of any value writes the text Kotlin gives it - a float as the JVM writes it, a <c>Char</c>'s code as a
/// number, <c>null</c> as <c>null</c> - and returns the builder; <c>appendLine</c> adds <c>\n</c>; <c>insert</c>,
/// <c>setLength</c>, <c>deleteCharAt</c> and <c>get</c> throw the JDK's <c>StringIndexOutOfBoundsException</c>, which the
/// IR's index out of range stands for, with its message; <c>reverse()</c> keeps a surrogate pair in its order, as
/// <c>AbstractStringBuilder.reverse</c> does; a negative capacity throws <c>NegativeArraySizeException("-1")</c>, the IR's
/// overflow. <c>buildString</c> fills a new builder through its lambda's implicit receiver, as the builders of #2835 do,
/// and is its text. Two builders are equal only where they are one.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region StringBuilders

  /// <summary>The class of the builders, made at the first use.</summary>
  private Container? _stringBuilder;

  /// <summary>The members of a builder an unqualified call in the lambda of <c>buildString</c> names.</summary>
  private static readonly HashSet<string> _textBuilderMembers = new(System.StringComparer.Ordinal) {
    "append", "appendLine", "insert", "setLength", "deleteCharAt", "reverse", "clear", "get", "isEmpty", "isNotEmpty"
  };

  private Container StringBuilderClass(KNode at) => this._stringBuilder ??= this.LibraryClass("StringBuilder", [("text", TypeRef("String"), IrType.String)], at, ["text"]);

  private IrType StringBuilderType(KNode at) => IrType.Object(this.StringBuilderClass(at).Type!);

  /// <summary>Whether a type is the class of the builders.</summary>
  private bool IsStringBuilder(IrType type) => this._stringBuilder is { } made && type == IrType.Object(made.Type!);

  /// <summary>The type a name of the builder's class spells; <see langword="null"/> for any other.</summary>
  private IrType? StringBuilderTypeNamed(KTypeRef type)
    => type is { Name: "StringBuilder" or "java.lang.StringBuilder" or "kotlin.text.StringBuilder", Arguments: [] } ? this.StringBuilderType(type) : null;

  /// <summary>Whether <c>StringBuilder(…)</c> is the library's: no class or function of the program has the name.</summary>
  private bool IsStringBuilderConstructor(string name)
    => name == "StringBuilder" && this.TypeNamed(name) is null && this.Scope.FindFunction(name) is null && !this._functions.ContainsKey(name);

  private IrExpr TextOf(IrExpr builder) => new IrFieldLoad(builder, this._stringBuilder!.Fields[0]);

  private IrExpr NewStringBuilder(IrExpr text, KNode at) {
    var type = this.StringBuilderClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [text]);
  }

  /// <summary>A capacity checked as the JDK's builder checks it: a negative one throws <c>NegativeArraySizeException</c> with the number.</summary>
  private void CheckCapacity(IrExpr capacity) {
    var size = this.Once(capacity, "capacity");
    this._pending.Add(new IrIf(Binary(IrBinaryOp.Less, size, Integer(0)), new IrBlock([
      new IrThrow(this.NewException(IrExceptionClass.OverflowException, new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [size])))
    ]), null));
  }

  /// <summary><c>StringBuilder(capacity)</c>: an empty builder, or <c>NegativeArraySizeException</c> for a negative capacity, where the call stands.</summary>
  private string BuilderOfCapacity(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder of capacity", type, [new IrLocal("capacity", IrType.I32)], parameters => [
      new IrIf(Binary(IrBinaryOp.Less, Local(parameters[0]), Integer(0)), new IrBlock([
        new IrThrow(this.NewException(IrExceptionClass.OverflowException, new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [Local(parameters[0])])))
      ]), null),
      new IrReturn(this.NewStringBuilder(new IrStrConst(""), at))
    ]);
  }

  /// <summary><c>StringBuilder()</c>, <c>StringBuilder(capacity)</c> and <c>StringBuilder(text)</c>.</summary>
  private IrExpr NewStringBuilder(KCall call) {
    switch (call.Arguments) {
      case [] when call.Trailing is null:
        return this.NewStringBuilder(new IrStrConst(""), call);
      case [var argument and not (KNamedArgument or KSpread)] when call.Trailing is null: {
        var value = this.Value(this.Expression(argument, null));
        if (value.Type == IrType.I32 && !this.IsChar(value))
          return new IrCall(this.BuilderOfCapacity(call), this.StringBuilderType(call), [value]);

        if (value.Type.IsString)
          return this.NewStringBuilder(value, call);

        if (this.IsStringBuilder(value.Type))
          return this.NewStringBuilder(this.TextOf(value), call);

        throw Refuse(KotlinFrontend.Function, call, $"StringBuilder of {this.An(value)} is outside the imported subset: it takes a capacity or a text");
      }
      default:
        throw Refuse(KotlinFrontend.Function, call, "StringBuilder takes a capacity, a text or nothing");
    }
  }

  /// <summary>A property of a builder: <c>length</c>; the others are refused.</summary>
  private IrExpr StringBuilderRead(IrExpr builder, KMember member) => member.Name switch {
    "length" => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [this.TextOf(builder)]),
    _ => throw StringBuilderMemberRefused(member, member.Name)
  };

  private static KotlinRefusal StringBuilderMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of StringBuilder is outside the imported subset");

  /// <summary>A function of a builder; <see langword="null"/> for one the subset does not have.</summary>
  private IrExpr? StringBuilderCall(IrExpr receiver, KMember member, KCall call) {
    if (call.Trailing is not null || call.Arguments is [.., KNamedArgument or KSpread])
      return null;

    var arguments = call.Arguments;
    IrExpr Argument(int index, IrType wanted) => this.Coerce(this.Value(this.Expression(arguments[index], wanted)), wanted, arguments[index]);
    // Each change is a call of a function of the module, so that the receiver and the arguments are evaluated where
    // the call stands, after the operands left of it: "" + sb.length + sb.append("x") reads the length first.
    IrExpr Appended(IrExpr text) => new IrCall(this.BuilderAppend(call), receiver.Type, [receiver, text]);

    switch (member.Name, arguments.Count) {
      case ("append", 1):
        return Appended(this.Text(this.Expression(arguments[0], null), arguments[0]));
      case ("appendLine", 1):
        return Appended(Concat(this.Text(this.Expression(arguments[0], null), arguments[0]), new IrStrConst("\n")));
      case ("appendLine", 0):
        return Appended(new IrStrConst("\n"));
      case ("insert", 2): {
        var at = Argument(0, IrType.I32);
        return new IrCall(this.BuilderInsert(call), receiver.Type, [receiver, at, this.Text(this.Expression(arguments[1], null), arguments[1])]);
      }
      case ("setLength", 1):
        return new IrCall(this.BuilderSetLength(call), IrType.Void, [receiver, Argument(0, IrType.I32)]);
      case ("deleteCharAt", 1):
        return new IrCall(this.BuilderDeleteAt(call), receiver.Type, [receiver, Argument(0, IrType.I32)]);
      case ("reverse", 0):
        return new IrCall(this.BuilderReverse(call), receiver.Type, [receiver]);
      case ("clear", 0):
        return new IrCall(this.BuilderClear(call), receiver.Type, [receiver]);
      case ("get", 1):
        return this.BuilderGet(receiver, arguments[0], call);
      case ("isEmpty" or "isNotEmpty", 0):
        return new IrBinary(member.Name == "isEmpty" ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [this.TextOf(receiver)]), Integer(0));
      case ("toString", 0):
        return this.TextOf(receiver);
      default:
        return null;
    }
  }

  /// <summary><c>append(x)</c> and <c>appendLine</c>: the text with <c>x</c>'s after it, the builder the result.</summary>
  private string BuilderAppend(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder append", type, [new IrLocal("builder", type), new IrLocal("appended", IrType.String)], parameters => [
      new IrFieldStore(Local(parameters[0]), this._stringBuilder!.Fields[0], Concat(this.TextOf(Local(parameters[0])), Local(parameters[1]))),
      new IrReturn(Local(parameters[0]))
    ]);
  }

  /// <summary><c>clear()</c>: no text, the builder the result.</summary>
  private string BuilderClear(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder clear", type, [new IrLocal("builder", type)], parameters => [
      new IrFieldStore(Local(parameters[0]), this._stringBuilder!.Fields[0], new IrStrConst("")),
      new IrReturn(Local(parameters[0]))
    ]);
  }

  /// <summary><c>builder[i]</c> and <c>builder.get(i)</c>: the code unit, or the JDK's "Index i out of bounds for length n".</summary>
  private IrExpr BuilderGet(IrExpr receiver, KExpression index, KNode at) {
    var position = this.Coerce(this.Value(this.Expression(index, IrType.I32)), IrType.I32, index);
    return this.Char(new IrCall(this.BuilderGetHelper(at), IrType.U16, [receiver, position]));
  }

  /// <summary>The message of the JDK's index check, <c>Index i out of bounds for length n</c>.</summary>
  private static IrExpr IndexMessage(IrExpr index, IrExpr length)
    => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("Index "), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [index]),
      new IrStrConst(" out of bounds for length "), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [length])]);

  private IrStmt Thrown(IrExpr message) => new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException, message));

  private string BuilderGetHelper(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder get", IrType.U16, [new IrLocal("builder", type), new IrLocal("index", IrType.I32)], parameters => {
      var (text, index) = (new IrLocal("text", IrType.String), Local(parameters[1]));
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(text)]);
      return [
        new IrDeclare(text, this.TextOf(Local(parameters[0]))),
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, index, Integer(0)), Binary(IrBinaryOp.GreaterOrEqual, index, length)), new IrBlock([this.Thrown(IndexMessage(index, length))]), null),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [Local(text), index]))
      ];
    });
  }

  /// <summary><c>insert(i, x)</c>: the text of <c>x</c> before the unit at <c>i</c>, or the JDK's "Range [i, n) out of bounds for length n".</summary>
  private string BuilderInsert(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder insert", type, [new IrLocal("builder", type), new IrLocal("offset", IrType.I32), new IrLocal("inserted", IrType.String)], parameters => {
      var (builder, offset) = (Local(parameters[0]), Local(parameters[1]));
      var text = new IrLocal("text", IrType.String);
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(text)]);
      var number = new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [length]);
      var message = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("Range ["), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [offset]),
        new IrStrConst(", "), number, new IrStrConst(") out of bounds for length "), number]);
      return [
        new IrDeclare(text, this.TextOf(builder)),
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, offset, Integer(0)), Binary(IrBinaryOp.Greater, offset, length)), new IrBlock([this.Thrown(message)]), null),
        new IrFieldStore(builder, this._stringBuilder!.Fields[0], new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
          new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Integer(0), offset]), Local(parameters[2]),
          new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), offset])])),
        new IrReturn(builder)
      ];
    });
  }

  /// <summary><c>setLength(n)</c>: the text cut to <c>n</c> units or padded with U+0000, or the JDK's "String index out of range: n" for a negative one.</summary>
  private string BuilderSetLength(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder set length", IrType.Void, [new IrLocal("builder", type), new IrLocal("length", IrType.I32)], parameters => {
      var (builder, wanted) = (Local(parameters[0]), Local(parameters[1]));
      var text = new IrLocal("text", IrType.String);
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(text)]);
      var message = Concat(new IrStrConst("String index out of range: "), new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [wanted]));
      return [
        new IrIf(Binary(IrBinaryOp.Less, wanted, Integer(0)), new IrBlock([this.Thrown(message)]), null),
        new IrDeclare(text, this.TextOf(builder)),
        new IrIf(Binary(IrBinaryOp.LessOrEqual, wanted, length),
          new IrBlock([new IrAssign(text, new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Integer(0), wanted]))]), null),
        new IrWhile(Binary(IrBinaryOp.Less, length, wanted), new IrBlock([new IrAssign(text, Concat(Local(text), new IrStrConst("\0")))])),
        new IrFieldStore(builder, this._stringBuilder!.Fields[0], Local(text))
      ];
    });
  }

  /// <summary><c>deleteCharAt(i)</c>: the text without the unit at <c>i</c>, or the JDK's "Index i out of bounds for length n".</summary>
  private string BuilderDeleteAt(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder delete at", type, [new IrLocal("builder", type), new IrLocal("index", IrType.I32)], parameters => {
      var (builder, index) = (Local(parameters[0]), Local(parameters[1]));
      var text = new IrLocal("text", IrType.String);
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(text)]);
      return [
        new IrDeclare(text, this.TextOf(builder)),
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, index, Integer(0)), Binary(IrBinaryOp.GreaterOrEqual, index, length)), new IrBlock([this.Thrown(IndexMessage(index, length))]), null),
        new IrFieldStore(builder, this._stringBuilder!.Fields[0], Concat(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Integer(0), index]),
          new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(text), Binary(IrBinaryOp.Add, index, Integer(1))]))),
        new IrReturn(builder)
      ];
    });
  }

  /// <summary>
  /// <c>reverse()</c>: the code units in the other order, where a low surrogate then lands before a high one the two
  /// swapped back, so that a pair stays a pair - and two units that were a reversed pair become one.
  /// </summary>
  private string BuilderReverse(KNode at) {
    var type = this.StringBuilderType(at);
    return this.Helper("string builder reverse", type, [new IrLocal("builder", type)], parameters => {
      var builder = Local(parameters[0]);
      var (text, units, index, unit) = (new IrLocal("text", IrType.String), new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("index", IrType.I32), new IrLocal("unit", IrType.U16));
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Local(text)]);
      IrExpr Between(IrExpr value, int low, int high) {
        var code = new IrConvert(IrType.I32, value);
        return Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, code, Integer(low)), Binary(IrBinaryOp.LessOrEqual, code, Integer(high)));
      }
      IrExpr At(IrExpr position) => new IrArrayLoad(Local(units), position);
      var next = Binary(IrBinaryOp.Add, Local(index), Integer(1));
      return [
        new IrDeclare(text, this.TextOf(builder)),
        new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), length)),
        new IrDeclare(index, Integer(0)),
        new IrFor(Binary(IrBinaryOp.Less, Local(index), length), new IrBlock([
          new IrStore(Local(units), Local(index), new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [Local(text), Binary(IrBinaryOp.Subtract, Binary(IrBinaryOp.Subtract, length, Local(index)), Integer(1))]))
        ]), new IrBlock([new IrAssign(index, next)])),
        new IrAssign(index, Integer(0)),
        new IrDeclare(unit, new IrConst(IrType.U16, 0)),
        new IrFor(Binary(IrBinaryOp.Less, next, length), new IrBlock([
          new IrIf(Binary(IrBinaryOp.LogicalAnd, Between(At(Local(index)), 0xDC00, 0xDFFF), Between(At(next), 0xD800, 0xDBFF)), new IrBlock([
            new IrAssign(unit, At(Local(index))),
            new IrStore(Local(units), Local(index), At(next)),
            new IrStore(Local(units), next, Local(unit)),
            new IrAssign(index, next)
          ]), null)
        ]), new IrBlock([new IrAssign(index, next)])),
        new IrFieldStore(builder, this._stringBuilder!.Fields[0], new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units)])),
        new IrReturn(builder)
      ];
    });
  }

  /// <summary>
  /// <c>buildString { … }</c> and <c>buildString(capacity) { … }</c>: a new builder the lambda fills through its implicit
  /// receiver, then its text; <see langword="null"/> where the call is none of them.
  /// </summary>
  private IrExpr? BuiltString(string name, KCall call) {
    if (name != "buildString" || LambdaOf(call) is not { } lambda || this.Scope.FindFunction(name) is not null || this._functions.ContainsKey(name))
      return null;

    var others = call.Trailing is null ? call.Arguments.Take(call.Arguments.Count - 1).ToList() : call.Arguments.ToList();
    if (others.Count > 1 || others is [KNamedArgument or KSpread or KLambda] || lambda.Parameters.Count > 0)
      throw Refuse(KotlinFrontend.Function, call, "buildString with these arguments is outside the imported subset: it takes a capacity and a lambda without parameters");

    this.RefuseEscapedBuilder(name, lambda);
    if (this.CalledInPlace(call, _ => IrType.String) is { } inPlace)
      return inPlace;

    var saved = this._pending.ToList();
    this._pending.Clear();
    if (others is [var capacity])
      this.CheckCapacity(this.Coerce(this.Value(this.Expression(capacity, IrType.I32)), IrType.I32, capacity));

    var statements = new List<IrStmt>(this._pending);
    this._pending.Clear();
    var builder = this.NewLocal("builder", this.StringBuilderType(call));
    statements.Add(new IrDeclare(builder, this.NewStringBuilder(new IrStrConst(""), call)));
    var hidden = $"{HiddenMark}builder{++this._hiddenNames}";
    this.Scope.Add(hidden, new Variable(builder, false));
    this._builders.Add(new Builder(lambda.Label ?? name, IrTypeKind.String, builder, hidden));
    try {
      this.Inline(lambda, name, [], IrType.Void, statements);
    } finally {
      this._builders.RemoveAt(this._builders.Count - 1);
    }

    this.Restore(saved, statements);
    return this.TextOf(new IrLocalRef(builder));
  }

  /// <summary>
  /// A call whose inlined statements would go before the statement it stands in, as a lambda called where it stands, as a
  /// <c>try</c> inside an expression is, where Kotlin evaluates something earlier in the statement that they could change or
  /// that has an effect; <see langword="null"/> where nothing is, and for the call inside that lambda.
  /// </summary>
  private IrExpr? CalledInPlace(KCall call, Func<KLambda, IrType> resultOf) {
    if (this._earlierOperands.TryGetValue(call, out var earlier) && earlier.All(this.IsSettled) || !this._inPlace.Add(call))
      return null;

    try {
      var body = new KLambda([], [new KExpressionStatement(call) { At = call.At }]) { At = call.At };
      var result = resultOf(body);
      return new IrInvoke(result, this.LambdaValue(body, IrType.Function(new IrFunctionType([], result))), []);
    } finally {
      this._inPlace.Remove(call);
    }
  }

  /// <summary>
  /// A call, or a <c>when</c> with its subject (#4733), whose lowering needs statements, with them kept where it stands
  /// as a block value (#4303) wherever Kotlin evaluates something earlier in the statement that they could change or
  /// that has an effect; a body that leaves by a jump goes in front of the statement, as a block value may not hold one,
  /// after what is evaluated before it (<see cref="Ordered{T}"/>).
  /// </summary>
  private IrExpr InPlace(KExpression call, Func<IrExpr> lower) {
    if (!this._earlierOperands.TryGetValue(call, out var earlier) || earlier.All(this.IsSettled))
      return lower();

    return this.Standing(lower);
  }

  /// <summary>What is lowered, with the statements it needs kept where it stands as a block value, unless one of them jumps.</summary>
  private IrExpr Standing(Func<IrExpr> lower) {
    var before = this._pending.Count;
    var value = lower();
    var needed = this._pending.Skip(before).ToList();
    if (needed.Count == 0 || needed.Any(IrBlockValue.Leaves))
      return value;

    this._pending.RemoveRange(before, needed.Count);
    var block = new IrBlockValue(new IrBlock(needed), value);
    return this.IsChar(value) ? this.Char(block) : block;
  }

  /// <summary>An operand evaluated before a call in its statement, as a value or as the receiver of a call.</summary>
  private readonly record struct EarlierOperand(KExpression Value, bool IsReceiver) {

    /// <summary>Whether it decides if what follows runs at all: the left of <c>&amp;&amp;</c> and <c>||</c>, behind which the statements of the right go.</summary>
    public bool Decides { get; init; }

  }

  /// <summary>The calls and every <c>when</c>, each with what Kotlin evaluates before it in the statement it stands in.</summary>
  private readonly Dictionary<KNode, IReadOnlyList<EarlierOperand>> _earlierOperands = new(ReferenceEqualityComparer.Instance);

  /// <summary>The calls of <c>buildString</c> being lowered as the body of a lambda called where they stand.</summary>
  private readonly HashSet<KNode> _inPlace = new(ReferenceEqualityComparer.Instance);

  /// <summary>Finds the operands before every call below a node, <paramref name="earlier"/> being those before the node.</summary>
  private void FindEarlierOperands(KNode node, IReadOnlyList<EarlierOperand> earlier) {
    switch (node) {
      case KCall call: {
        this._earlierOperands[call] = earlier;
        var receiver = call.Callee switch { KMember member => member.Receiver, KName => null, var callee => callee };

        if (receiver is not null) {
          this.FindEarlierOperands(receiver, earlier);
          earlier = [.. earlier, new(receiver, true)];
        }

        this.FindInOrder([.. call.Arguments, .. call.Trailing is { } trailing ? [trailing] : (KNode[])[]], earlier);
        break;
      }
      case KIf conditional:
        this.FindEarlierOperands(conditional.Condition, earlier);
        this.FindEarlierOperands(conditional.Then, earlier);
        if (conditional.Else is { } otherwise)
          this.FindEarlierOperands(otherwise, earlier);

        break;
      // The right of an elvis runs only where the left is null, so the elvis itself, never settled, stands before it.
      case KBinary { Operator: "?:" } elvis:
        this.FindEarlierOperands(elvis.Left, earlier);
        this.FindEarlierOperands(elvis.Right, [.. earlier, new(elvis, false)]);
        break;
      case KBinary { Operator: "&&" or "||" } choice:
        this.FindEarlierOperands(choice.Left, earlier);
        this.FindEarlierOperands(choice.Right, [.. earlier, new(choice.Left, false) { Decides = true }]);
        break;
      // contains of the right operand: its parts come before the value (#4544).
      case KBinary { Operator: "in" or "!in" } test:
        this._earlierOperands[test] = earlier;
        this.FindInOrder([test.Right, test.Left], earlier);
        break;
      case KAssignment { Operator: "=", Target: KName } assignment:
        this.FindEarlierOperands(assignment.Value, []);
        break;
      case KAssignment assignment:
        this.FindInOrder([assignment.Target, assignment.Value], []);
        break;
      case KExpression and not (KLambda or KObjectExpression or KWhen or KTry or KJumpExpression):
        this.FindInOrder([.. KotlinAstWalker.Children(node)], earlier);
        break;
      case KWhen or KWhenEntry:
        if (node is KWhen)
          this._earlierOperands[node] = earlier;

        foreach (var child in KotlinAstWalker.Children(node))
          this.FindEarlierOperands(child, earlier);

        break;
      // The walker does not enter a class or an object: their parts are walked here, one by one (#4303).
      case KClass type:
        foreach (var value in (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KExpression>())
          this.FindEarlierOperands(value, []);

        foreach (var arguments in type.Supertypes.Select(super => super.Arguments ?? []).Concat(type.Entries.Select(entry => entry.Arguments)))
          this.FindInOrder(arguments, []);

        foreach (var member in type.Members)
          this.FindEarlierOperands(member, []);

        break;
      case KObject single:
        foreach (var super in single.Supertypes)
          this.FindInOrder(super.Arguments ?? [], []);

        foreach (var member in single.Members)
          this.FindEarlierOperands(member, []);

        break;
      default:
        foreach (var child in KotlinAstWalker.Children(node))
          this.FindEarlierOperands(child, []);

        break;
    }
  }

  private void FindInOrder(IReadOnlyList<KNode> nodes, IReadOnlyList<EarlierOperand> earlier) {
    foreach (var node in nodes) {
      this.FindEarlierOperands(node, earlier);
      if (node is KExpression value)
        earlier = [.. earlier, new(value, false)];
    }
  }

  /// <summary>
  /// Whether an operand has no effect and nothing a call after it does changes what it is: a literal, a
  /// <c>val</c> of the function that holds a number, a character or a string, or as a receiver any object, and a text of those.
  /// </summary>
  private bool IsSettled(EarlierOperand operand) => operand.Value switch {
    KInteger or KFloat or KBoolean or KChar or KString or KNull or KLambda => true,
    KName { Name: "this" } => operand.IsReceiver,
    KName name => this.Scope.Find(name.Name) is { Mutable: false, Local.Type: var type }
      && (operand.IsReceiver || (type.IsOptional ? type.Underlying! : type) is { } held && (held.IsNumeric || held.IsString || held == IrType.Bool)),
    KNamedArgument named => this.IsSettled(new EarlierOperand(named.Value, false)),
    KTemplate template => template.Parts.All(part => this.IsSettled(new EarlierOperand(part, false))),
    KBinary { Operator: "+" } sum => this.IsSettled(new EarlierOperand(sum.Left, false)) && this.IsSettled(new EarlierOperand(sum.Right, false)),
    _ => false
  };

  #endregion

}
