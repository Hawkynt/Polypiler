using System.Collections.Generic;
using System.Linq;
using System.Text;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The strings of JavaScript: the constructs <see cref="JavaScriptStringApi"/> lists, each as the
/// operations of the IR it means. A JavaScript string is a sequence of UTF-16 code units, searched,
/// compared and cut by code unit; only <c>for…of</c> and <c>codePointAt</c> see code points. Where a
/// method clamps a position or answers <c>NaN</c> or <c>""</c> outside the string, the clamping and
/// the answer are spelled out; an operand read twice for that has to be free of effects.
/// </summary>
internal sealed partial class Lowering {

  private static readonly IrType _str = IrType.String;

  private static IrIntrinsic Str(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrExpr Min(IrExpr a, IrExpr b) => Str(IrIntrinsicOp.Min, IrType.I32, a, b);

  private static IrExpr Max(IrExpr a, IrExpr b) => Str(IrIntrinsicOp.Max, IrType.I32, a, b);

  /// <summary>A string expression, or the lowering of one: a literal, a template, an element, a method of a string, <c>String.fromCharCode</c>; <see langword="null"/> for anything else.</summary>
  private IrExpr? StringExpression(Node node) {
    switch (node) {
      case StringLiteral literal:
        return new IrStrConst(literal.Value);
      case TemplateLiteral template:
        return this.Template(template);
      case TaggedTemplateExpression tagged:
        throw this.Unsupported(tagged, $"the tagged template {types.Text(tagged.Tag)}");
      case RegExpLiteral expression:
        throw this.Unsupported(expression, "a regular expression");
      case MemberExpression member when types.Of(member.Object).IsDynamic && (member.Computed || member.Property is Identifier { Name: "length" }):
        return this.VariantMember(member);
      case MemberExpression member when types.Of(member.Object).Kind == JsKind.String:
        var text = this.Expression(member.Object);
        // s[i] is undefined outside the string, which no value of the IR is: the read traps there, as reading an array does (caveat js-oob-read).
        this.AccessesElements |= member.Computed;
        return member.Computed
          ? Str(IrIntrinsicOp.StrFromCodeUnit, _str, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, this.Index(member.Property)))
          : member.Property is Identifier { Name: "length" } ? Str(IrIntrinsicOp.StrLength, IrType.I32, text) : throw this.Unsupported(member, types.Text(member));
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } callee } call:
        var receiver = types.Of(callee.Object);
        if (receiver.IsDynamic && types.Of(call).Kind != JsKind.Unknown)
          return this.VariantMethod(call, callee, method);

        if (receiver is { Kind: JsKind.Array, Element.Kind: JsKind.String or JsKind.Number or JsKind.Boolean or JsKind.BigInt } && method == "join")
          return this.Join(call, callee);

        if (receiver.Kind == JsKind.String)
          return this.Method(call, callee, method);

        if (method == "apply" && callee.Object is MemberExpression applied && types.Names.Library(applied) is "String.fromCharCode")
          return this.FromCharCodeApply(call);

        return types.Names.Library(callee) is "String.fromCharCode" ? this.FromCharCode(call) : null;
      default:
        return null;
    }
  }

  /// <summary>A template literal: its cooked texts and its holes, each of which has to be a string, joined.</summary>
  private IrExpr Template(TemplateLiteral template) {
    var pieces = new List<IrExpr>();
    for (var index = 0; index < template.Quasis.Count; ++index) {
      if (template.Quasis[index].Value.Cooked is { Length: > 0 } cooked)
        pieces.Add(new IrStrConst(cooked));

      if (index < template.Expressions.Count)
        pieces.Add(this.Written(template.Expressions[index], "a template hole"));
    }

    return pieces.Count switch {
      0 => new IrStrConst(""),
      1 when pieces[0].Type.IsString => pieces[0],
      _ => Str(IrIntrinsicOp.StrConcat, _str, [.. pieces])
    };
  }

  /// <summary>
  /// <c>console.log</c>, <c>info</c> and <c>debug</c> as a statement write a line to standard output,
  /// <c>console.warn</c> and <c>error</c> to standard error (#2411): the strings given, separated by a
  /// space as node writes them. An argument that is no string is refused, as node writes other values
  /// in its own notation; <see langword="false"/> where the call is none of these.
  /// </summary>
  private bool Console(CallExpression call, List<IrStmt> into) {
    if (call.Callee is not MemberExpression { Computed: false, Object: Identifier { Name: "console" } console, Property: Identifier { Name: var method } }
        || method is not ("log" or "info" or "debug" or "warn" or "error")
        || this._model.Bindings.ContainsKey(console))
      return false;

    var pieces = new List<IrExpr>();
    foreach (var argument in call.Arguments) {
      if (pieces.Count > 0)
        pieces.Add(new IrStrConst(" "));
      pieces.Add(this.Text(argument, $"what console.{method} writes"));
    }

    pieces.Add(new IrStrConst("\n"));
    var line = pieces.Count == 1 ? pieces[0] : Str(IrIntrinsicOp.StrConcat, _str, [.. pieces]);
    into.Add(new IrExprStmt(IrHost.Of(method is "warn" or "error" ? IrHostOp.WriteError : IrHostOp.WriteOutput, line)));
    return true;
  }

  /// <summary>A value that has to be a string; a number is refused as the conversion to text it would be.</summary>
  private IrExpr Text(Node node, string role) {
    var value = this.Evaluate(node);
    return value.Type.Kind switch {
      JsKind.String => value.Expr,
      JsKind.Number or JsKind.BigInt => throw this.Unsupported(node, $"{value.Type.Describe()} as {role}, {JavaScriptStringApi.NumberText}"),
      _ => throw this.Unsupported(node, $"{value.Type.Describe()} as {role}")
    };
  }

  /// <summary>Strings joined by <c>+</c>, flattened into one concatenation.</summary>
  private IrExpr Concatenation(Node left, Node right) {
    var pieces = new List<IrExpr>();
    void Add(Node node) {
      if (node is BinaryExpression { Operator: Operator.Addition } sum && types.Decide(Operator.Addition, sum.Left, sum.Right, Coercion.None).Plan == Plan.Concat && !this._substitutes.ContainsKey(node)) {
        Add(sum.Left);
        Add(sum.Right);
      } else {
        pieces.Add(this.Written(node, "a part of a concatenation"));
      }
    }

    Add(left);
    Add(right);
    return Str(IrIntrinsicOp.StrConcat, _str, [.. pieces]);
  }

  /// <summary>
  /// <c>typeof x</c> of a value whose kind the types know (#1372): the constant of that kind, and of a
  /// value an absent value may reach a test of absence - <c>typeof null</c> is <c>object</c>,
  /// <c>typeof undefined</c> is <c>undefined</c>. An operand with an effect is evaluated once for it (#3033);
  /// a place both absent values reach cannot be told apart.
  /// </summary>
  private IrExpr TypeOf(UnaryExpression unary) {
    // A function written in place is made, never run, and nothing reads it (#4509).
    if (unary.Argument is ArrowFunctionExpression or FunctionExpression)
      return new IrStrConst("function");

    var type = types.Of(unary.Argument);
    // Of a variant the tag tells (#1989): null is "object", undefined "undefined".
    if (type.IsDynamic)
      return this.Helper(JsHelpers.TypeOf, _str, this.Boxed(this.Evaluate(unary.Argument), unary.Argument));

    // Of a BigInt or a Number the tag of the union tells (#3015).
    if (type.IsBigOrNumber)
      return this.Split(this.Evaluate(unary.Argument), member => new IrStrConst(member.Type.Kind == JsKind.BigInt ? "bigint" : "number"));

    var kind = type.Kind switch {
      JsKind.Boolean => "boolean",
      JsKind.Number => "number",
      JsKind.BigInt => "bigint",
      JsKind.String => "string",
      JsKind.Function => "function",
      JsKind.Undefined => "undefined",
      JsKind.Array or JsKind.Record or JsKind.Object or JsKind.Map or JsKind.Set or JsKind.Sequence => "object",
      JsKind.Null => type.MayBeNull && type.MayBeUndefined ? null : type.MayBeNull ? "object" : "undefined",
      _ => null
    };
    if (kind is null && type.Kind is JsKind.Conflict or JsKind.Null)
      throw this.Refuse(unary, JavaScriptFrontend.MixedKindsDescriptor, $"typeof of '{types.Text(unary.Argument)}', which holds {(type.Kind == JsKind.Conflict ? $"both {type.Kinds.First} and {type.Kinds.Second}" : "both null and undefined")}");

    if (kind is null)
      throw this.Unsupported(unary, $"typeof of {types.Text(unary.Argument)}, whose kind is not known");

    // An operand with an effect is evaluated once, for the effect, and typeof tells the kind of what it gives (ECMA-262 §13.5.3); so
    // is one that may throw, a read of a property of what may be null or undefined, whose TypeError is the typeof's (#4205).
    var value = this.Expression(unary.Argument);
    var throws = this.MayThrow(unary.Argument);
    if (TestsClass(value) || !throws && ReadsThroughClassTest(value))
      throw this.Unsupported(unary, $"typeof of {types.Text(unary.Argument)}, which only some of the classes below declare");

    var effect = IrTree.Nodes(value).Any(HasEffect);
    IrExpr Constant() => effect || throws ? new IrBlockValue(new IrBlock([.. throws ? this.Evaluated(value) : this.Discarded(value)]), new IrStrConst(kind)) : new IrStrConst(kind);

    // Of an object, an array or null alike typeof is object; where an absent value of another spelling reaches the value, a test tells.
    if (type.Kind == JsKind.Null || !type.IsAbsent)
      return Constant();

    var (first, again) = effect ? this.Bound(value) : (value, value);

    // Of an optional of both missing values typeof tells which one it holds (#2029).
    if (HoldsBoth(value.Type))
      return new IrConditional(IsNull(first), new IrStrConst("object"), new IrConditional(new IrIsNone(again), new IrStrConst("undefined"), new IrStrConst(kind)));

    if (type.MayBeNull && type.MayBeUndefined)
      throw this.Refuse(unary, JavaScriptFrontend.MixedKindsDescriptor, $"typeof of '{types.Text(unary.Argument)}', which holds both null and undefined");

    var absent = type.MayBeNull ? "object" : "undefined";
    if (absent == kind)
      return Constant();

    return new IrConditional(value.Type.IsOptional ? new IrIsNone(first) : new IrIsNull(first), new IrStrConst(absent), new IrStrConst(kind));
  }

  /// <summary>
  /// Whether a node does more than give a value: a call of any kind, a step, an allocation, an operation of a collection or the
  /// host other than the count of a list, or statements in front of a value, as an assignment is lowered to. Of statements that
  /// only declare a temporary the values count, which a walk of the tree meets as nodes of their own.
  /// </summary>
  private static bool HasEffect(IrExpr part) => part switch {
    IrCall or IrMethodCall or IrInvoke or IrForeignCall or IrHost or IrNew => true,
    IrCollection { Op: IrCollectionOp.ListCount } => false,
    IrStep or IrBind or IrCollection or IrSequence or IrCursor => true,
    IrAwait or IrAsync or IrThrowExpression => true,
    IrBlockValue { Body: var body } => body.Statements.Any(statement => statement is not IrDeclare),
    _ => false
  };

  /// <summary>
  /// The statements that evaluate a value for its effects and drop it: a call, a step or an allocation as it stands, an
  /// assignment without the read of what it assigned, and anything else into a temporary, as an operator or a choice between
  /// values is no statement in most targets.
  /// </summary>
  private IEnumerable<IrStmt> Discarded(IrExpr value) => value switch {
    _ when !IrTree.Nodes(value).Any(HasEffect) => [],
    IrBlockValue block => [.. block.Body.Statements, .. this.Discarded(block.Value)],
    _ => this.Evaluated(value)
  };

  /// <summary>
  /// The statements that evaluate a value and drop it as <see cref="Discarded"/> does, but also where it has no effect, for what it
  /// may throw (#4205).
  /// </summary>
  private IEnumerable<IrStmt> Evaluated(IrExpr value) {
    switch (value) {
      case IrBlockValue block:
        return [.. block.Body.Statements, .. this.Evaluated(block.Value)];
      case IrCall or IrMethodCall or IrInvoke or IrNew or IrStep:
        return [new IrExprStmt(value)];
      case IrNull { Type.Kind: IrTypeKind.Void }:
        return [];
      default:
        var temporary = new IrLocal($"$t{this._locals.Count}", value.Type);
        this._locals.Add(temporary);
        return [new IrDeclare(temporary, value)];
    }
  }

  /// <summary>
  /// Whether evaluating an expression may throw though it has no effect (#4205): a read of a property, not through <c>?.</c>, of a
  /// value that may be null or undefined - <c>a.length</c> of an array a caller passes null for, <c>b.k.length</c> of a property an
  /// object of a class above the declaring one reads as undefined (#2931). A function in it is made, not run.
  /// </summary>
  private bool MayThrow(Node operand)
    => Contains(operand, node => node is MemberExpression { Optional: false, Object: not (ThisExpression or Super) } member && types.Of(member.Object).IsAbsent);

  /// <summary>A comparison of two strings: equality by code unit, order by the sign of the ordinal comparison (ECMA-262 §7.2.13).</summary>
  private IrExpr StringComparison(Operator op, Node left, Node right) {
    // null === undefined is false, but both are the one null of a string here: where one may meet the other, they are told apart (#2936).
    if (op is Operator.StrictEquality or Operator.StrictInequality && types.Of(left) is var one && types.Of(right) is var other
        && (one.MayBeNull && other.MayBeUndefined || one.MayBeUndefined && other.MayBeNull))
      throw this.Refuse(left, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(left)}' and '{types.Text(right)}' may be null and undefined, and the program tells them apart");

    var (first, second) = (this.Expression(left), this.Expression(right));
    // Two constants, as typeof of a known kind and a literal are, compare when the module is imported (#1372).
    if (first is IrStrConst { Value: var a } && second is IrStrConst { Value: var b } && op is Operator.Equality or Operator.StrictEquality or Operator.Inequality or Operator.StrictInequality)
      return new IrConst(IrType.Bool, (a == b) == op is Operator.Equality or Operator.StrictEquality ? 1 : 0);

    return op switch {
      Operator.Equality or Operator.StrictEquality => Str(IrIntrinsicOp.StrEquals, IrType.Bool, first, second),
      Operator.Inequality or Operator.StrictInequality => new IrUnary(IrUnaryOp.LogicalNot, Str(IrIntrinsicOp.StrEquals, IrType.Bool, first, second)),
      _ => new IrBinary(Operation(op), Str(IrIntrinsicOp.StrCompareOrdinal, IrType.I32, first, second), I32(0))
    };
  }

  /// <summary>
  /// The statements that evaluate the operands of the string method being lowered which its translation
  /// reads twice and which have an effect, each once into a local and in the order JavaScript evaluates
  /// them (#2477).
  /// </summary>
  private List<IrStmt>? _spills;

  /// <summary>The local each operand of <see cref="_spills"/> was evaluated into, so that a second read of the same operand reads it too.</summary>
  private readonly Dictionary<IrExpr, IrLocalRef> _spilled = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// An operand that is read twice: one free of effects as it is, one with an effect - a call, a step, an
  /// assignment - evaluated once into a local of the method's spills, which the reads then read (#2477).
  /// </summary>
  private IrExpr Twice(IrExpr value)
    => IrTree.Nodes(value).Any(part => part is IrCall or IrStep or IrBlockValue) ? this.Spill(value) : value;

  private IrLocalRef Spill(IrExpr value) {
    if (this._spilled.TryGetValue(value, out var known))
      return known;

    var local = new IrLocal($"$t{this._locals.Count}", value.Type);
    this._locals.Add(local);
    this._spills!.Add(new IrDeclare(local, value));
    return this._spilled[value] = new IrLocalRef(local);
  }

  /// <summary>
  /// An index as the <c>i32</c> the string operations take: a <c>u32</c> one of 2^31 or more is past every
  /// string, where the read traps as a read outside does (caveat js-oob-read); a check before it keeps it from there.
  /// </summary>
  private static IrExpr Signed(IrExpr index) => index.Type == IrType.U32 ? new IrConvert(IrType.I32, index, IrConversion.Trap) : index;

  /// <summary>
  /// Whether the arguments of a method may change the receiver before the method reads it again: a constant never, a
  /// variable by an assignment or a step among them, anything else - a field, a variable of the module, a call - by those
  /// or by a call, which may write it.
  /// </summary>
  private static bool Changeable(IrExpr receiver, IReadOnlyList<Node> arguments) => receiver switch {
    IrStrConst or IrConstRef => false,
    IrLocalRef => arguments.Any(argument => Contains(argument, part => part is UpdateExpression or AssignmentExpression)),
    _ => arguments.Any(argument => Contains(argument, part => part is CallExpression or NewExpression or UpdateExpression or AssignmentExpression or AwaitExpression or YieldExpression or TaggedTemplateExpression))
  };

  /// <summary>
  /// A position a method clamps to the string: ToIntegerOrInfinity of the number - a NaN is 0, a
  /// fraction is cut off - as an <c>i32</c> that saturates; the method clamps it to the length.
  /// </summary>
  private IrExpr StringPosition(Node node) => this.StringPosition(node, this.Evaluate(node));

  private IrExpr StringPosition(Node node, Typed value) {
    if (value.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"{value.Type.Describe()} as a position");

    return value.Type.IsInteger && value.Type.Within(IrType.I32)
      ? Convert(value.Expr, IrType.I32)
      : new IrConvert(IrType.I32, this.Float(value, node), IrConversion.Saturate);
  }

  /// <summary>A position clamped to <c>[0, length]</c>.</summary>
  private static IrExpr Clamped(IrExpr position, IrExpr length) => Min(Max(position, I32(0)), length);

  /// <summary>A method of a string, as <see cref="JavaScriptStringApi"/> lists it; any other is refused by name.</summary>
  private IrExpr Method(CallExpression call, MemberExpression callee, string method) {
    var outer = this._spills;
    var spills = this._spills = [];
    try {
      var result = this.MethodOnce(call, callee, method);
      return spills.Count == 0 ? result : new IrBlockValue(new IrBlock(spills), result);
    } finally {
      this._spills = outer;
    }
  }

  private IrExpr MethodOnce(CallExpression call, MemberExpression callee, string method) {
    var arguments = call.Arguments;
    if (arguments.Any(argument => argument is SpreadElement))
      throw this.Unsupported(call, "a spread argument");

    void Takes(int least, int most) {
      if (arguments.Count < least || arguments.Count > most)
        throw this.Unsupported(call, $"{method} with {arguments.Count} arguments");
    }

    var text = this.Expression(callee.Object);
    // An argument with an effect is evaluated before the method reads the receiver again: the receiver, which JavaScript evaluates first, is kept as it was.
    if (Changeable(text, arguments))
      text = this.Spill(text);

    IrExpr Length() => Str(IrIntrinsicOp.StrLength, IrType.I32, this.Twice(text));
    IrExpr Needle(int index) => this.Needle(arguments[index], method);
    switch (method) {
      case "charCodeAt" or "charAt":
        Takes(0, 1);
        text = this.Twice(text);
        var at = arguments.Count == 0 ? I32(0) : this.Twice(this.Index(arguments[0]));
        // An index of 2^31 or more is a u32 (#2477): no negative one to rule out, and past every string.
        IrExpr inside = at.Type == IrType.U32
          ? new IrBinary(IrBinaryOp.Less, at, new IrConvert(IrType.U32, Length()))
          : new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, at, I32(0)), new IrBinary(IrBinaryOp.Less, at, Length()));
        var unit = Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, Signed(at));
        // Outside the string charCodeAt is NaN and charAt the empty string.
        return method == "charCodeAt"
          ? new IrConditional(inside, new IrConvert(IrType.F64, unit), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN)))
          : new IrConditional(inside, Str(IrIntrinsicOp.StrFromCodeUnit, _str, unit), new IrStrConst(""));
      case "at":
        Takes(1, 1);
        text = this.Twice(text);
        var from = this.Twice(Signed(this.Index(arguments[0])));
        // A negative index counts from the end; outside the string at() is undefined, and the read traps there (caveat js-oob-read).
        this.AccessesElements = true;
        var counted = new IrConditional(new IrBinary(IrBinaryOp.Less, from, I32(0)), new IrBinary(IrBinaryOp.Add, Length(), from), from);
        return Str(IrIntrinsicOp.StrFromCodeUnit, _str, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, counted));
      case "codePointAt":
        Takes(1, 1);
        // Outside the string codePointAt is undefined, and the read traps there (caveat js-oob-read, #1367).
        this.AccessesElements = true;
        return Str(IrIntrinsicOp.StrCodePointAt, IrType.I32, text, Signed(this.Index(arguments[0])));
      case "substring":
        Takes(1, 2);
        text = this.Twice(text);
        var start = Clamped(this.StringPosition(arguments[0]), Length());
        if (arguments.Count == 1)
          return Str(IrIntrinsicOp.StrSubstring, _str, text, start);

        // substring takes the smaller of its two positions as the start: the two are swapped when they come in the other order.
        start = this.Twice(start);
        var end = this.Twice(Clamped(this.StringPosition(arguments[1], this.End(arguments[1])), Length()));
        return Str(IrIntrinsicOp.StrSubstring, _str, text, Min(start, end), new IrBinary(IrBinaryOp.Subtract, Max(start, end), Min(start, end)));
      case "slice":
        Takes(1, 2);
        text = this.Twice(text);
        IrExpr Relative(Node position, Typed given) {
          var value = this.Twice(this.StringPosition(position, given));
          return new IrConditional(new IrBinary(IrBinaryOp.Less, value, I32(0)), Max(new IrBinary(IrBinaryOp.Add, Length(), value), I32(0)), Min(value, Length()));
        }

        var first = this.Twice(Relative(arguments[0], this.Evaluate(arguments[0])));
        var last = arguments.Count == 1 ? Length() : Relative(arguments[1], this.End(arguments[1]));
        return Str(IrIntrinsicOp.StrSubstring, _str, text, first, Max(new IrBinary(IrBinaryOp.Subtract, last, first), I32(0)));
      case "substr":
        // Annex B (B.2.2.1): the start counts from the end where it is negative, the length is cut to what the string has left.
        Takes(1, 2);
        text = this.Twice(text);
        var begin = this.Twice(this.StringPosition(arguments[0]));
        begin = this.Twice(new IrConditional(new IrBinary(IrBinaryOp.Less, begin, I32(0)),
          Max(new IrBinary(IrBinaryOp.Add, Length(), begin), I32(0)), Min(begin, Length())));
        var left = new IrBinary(IrBinaryOp.Subtract, Length(), begin);
        var taken = arguments.Count == 1 ? left : Min(Max(this.StringPosition(arguments[1], this.End(arguments[1])), I32(0)), left);
        return Str(IrIntrinsicOp.StrSubstring, _str, text, begin, taken);
      case "indexOf":
        Takes(1, 2);
        var needle = Needle(0);
        return arguments.Count == 1
          ? Str(IrIntrinsicOp.StrIndexOf, IrType.I32, text, needle)
          : Str(IrIntrinsicOp.StrIndexOf, IrType.I32, this.Twice(text), needle, Clamped(this.StringPosition(arguments[1]), Length()));
      case "lastIndexOf":
        Takes(1, 2);
        var sought = Needle(0);
        if (arguments.Count == 1)
          return Str(IrIntrinsicOp.StrLastIndexOf, IrType.I32, text, sought);

        // A position that is NaN means the end, which the saturation would make 0: only an integer is taken.
        var position = this.Evaluate(arguments[1]);
        if (!position.Type.IsInteger || !position.Type.Within(IrType.I32))
          throw this.Unsupported(arguments[1], $"lastIndexOf from {position.Type.Describe()}, which is no proven integer");

        return Str(IrIntrinsicOp.StrLastIndexOf, IrType.I32, this.Twice(text), sought, Clamped(Convert(position.Expr, IrType.I32), Length()));
      case "includes" or "startsWith" or "endsWith":
        Takes(1, 1);
        var op = method switch { "includes" => IrIntrinsicOp.StrContains, "startsWith" => IrIntrinsicOp.StrStartsWith, _ => IrIntrinsicOp.StrEndsWith };
        return Str(op, IrType.Bool, text, Needle(0));
      case "concat":
        return arguments.Count == 0 ? text : Str(IrIntrinsicOp.StrConcat, _str, [text, .. arguments.Select(argument => this.Written(argument, "an argument of concat"))]);
      case "replace" or "replaceAll":
        Takes(2, 2);
        return this.Replace(call, text, method);
      case "split" when arguments is [RegExpLiteral separator]:
        return this.SplitUnits(text, separator);
      case "split":
        Takes(1, 2);
        // split takes its limit through ToUint32; one of 2^31 or more is as good as none, which -1 says.
        IrExpr limit = arguments.Count == 1 ? I32(-1) : new IrConvert(IrType.I32, this.Uint32(arguments[1]));
        return Str(IrIntrinsicOp.StrSplit, IrType.Array(_str), text, Needle(0), limit);
      case "trim" or "trimStart" or "trimEnd":
        Takes(0, 0);
        var trim = method switch { "trim" => IrIntrinsicOp.StrTrim, "trimStart" => IrIntrinsicOp.StrTrimStart, _ => IrIntrinsicOp.StrTrimEnd };
        return Str(trim, _str, text, StringOperations.Set(WhitespaceSet.Ecma));
      case "padStart" or "padEnd":
        Takes(1, 2);
        var length = this.StringPosition(arguments[0]);
        var filler = arguments.Count == 1 ? new IrStrConst(" ") : Needle(1);
        return Str(method == "padStart" ? IrIntrinsicOp.StrPadStart : IrIntrinsicOp.StrPadEnd, _str, text, length, filler);
      case "repeat":
        Takes(1, 1);
        return Str(IrIntrinsicOp.StrRepeat, _str, text, this.StringPosition(arguments[0]));
      case "localeCompare":
        // Without locales or options, ICU's root collation, which is a table on ASCII (#3007).
        if (arguments.Count > 1)
          throw this.Unsupported(call, "localeCompare with locales or options, which depend on the locale");

        Takes(1, 1);
        return this.Helper(JsHelpers.LocaleCompare, IrType.I32, text, this.Text(arguments[0], "an argument of localeCompare"));
      case "toLocaleUpperCase" or "toLocaleLowerCase":
        throw this.Unsupported(call, $"{method}, which depends on the locale");
      case "toUpperCase" or "toLowerCase":
        Takes(0, 0);
        return new IrCall(this.CaseMapping(method == "toLowerCase"), _str, [text]);
      default:
        throw this.Unsupported(call, method);
    }
  }

  /// <summary>
  /// The case mapping of <c>toLowerCase</c> and <c>toUpperCase</c> (ECMA-262 §22.1.3.28, §22.1.3.30; #2470):
  /// Unicode's default full case mapping, the final sigma rule in the lower one, built from the tables of
  /// the Unicode Character Database the Python frontend's <c>str.lower</c> and <c>upper</c> share.
  /// </summary>
  public static IrCaseMapping Casing { get; } = new(JsHelpers.Prefix);

  /// <summary>The case-mapping functions the module calls, which <see cref="IrCaseMapping.Closure"/> completes.</summary>
  public HashSet<string> CaseMappings { get; } = [];

  private string CaseMapping(bool lower) {
    var name = lower ? Casing.Lower : Casing.Upper;
    this.CaseMappings.Add(name);
    return name;
  }

  /// <summary>A needle or separator, which has to be a string; a regular expression is refused.</summary>
  private IrExpr Needle(Node node, string method)
    => node is RegExpLiteral ? throw this.Unsupported(node, $"{method} with a regular expression") : this.Text(node, $"an argument of {method}");

  /// <summary>
  /// <c>replace</c> and <c>replaceAll</c> with a string to find. The replacement is a pattern: its
  /// <c>$$</c> and <c>$&amp;</c> are spelled out here, which needs it to be a constant; a pattern that
  /// stands for a part of the string around the match is refused. <c>replaceAll</c> with an empty
  /// needle inserts between every two code units, which no operation does: it needs a needle that is
  /// a constant other than the empty string.
  /// </summary>
  private IrExpr Replace(CallExpression call, IrExpr text, string method) {
    var (needleNode, replacementNode) = (call.Arguments[0], call.Arguments[1]);
    if (needleNode is RegExpLiteral expression)
      return this.ReplaceUnits(call, text, method, expression);

    var needle = this.Needle(needleNode, method);
    if (method == "replaceAll" && needle is not IrStrConst { Value.Length: > 0 })
      throw this.Unsupported(needleNode, "replaceAll with a needle that may be empty");

    var pattern = replacementNode switch {
      StringLiteral literal => literal.Value,
      TemplateLiteral { Expressions.Count: 0 } template => template.Quasis[0].Value.Cooked,
      _ => null
    } ?? throw this.Unsupported(replacementNode, $"{method} with a replacement that is no constant, which may hold a $ pattern");

    // $& reads the needle a second time.
    if (pattern.Contains("$&", System.StringComparison.Ordinal))
      needle = this.Twice(needle);

    var pieces = new List<IrExpr>();
    var literalText = new StringBuilder();
    void Flush() {
      if (literalText.Length > 0)
        pieces.Add(new IrStrConst(literalText.ToString()));

      literalText.Clear();
    }

    for (var index = 0; index < pattern.Length; ++index) {
      if (pattern[index] != '$' || index + 1 == pattern.Length) {
        literalText.Append(pattern[index]);
        continue;
      }

      switch (pattern[index + 1]) {
        case '$':
          literalText.Append('$');
          ++index;
          break;
        case '&':
          Flush();
          pieces.Add(this.Twice(needle));
          ++index;
          break;
        case '`' or '\'' or >= '0' and <= '9' or '<':
          throw this.Unsupported(replacementNode, $"{method} with the pattern ${pattern[index + 1]} in its replacement");
        default:
          literalText.Append('$');
          break;
      }
    }

    Flush();
    IrExpr replacement = pieces.Count switch {
      0 => new IrStrConst(""),
      1 => pieces[0],
      _ => Str(IrIntrinsicOp.StrConcat, _str, [.. pieces])
    };
    return Str(method == "replace" ? IrIntrinsicOp.StrReplaceFirst : IrIntrinsicOp.StrReplaceAll, _str, text, needle, replacement);
  }

  /// <summary><c>join</c> on an array of strings, with the comma when no separator is given.</summary>
  private IrExpr Join(CallExpression call, MemberExpression callee) {
    if (call.Arguments.Count > 1)
      throw this.Unsupported(call, $"join with {call.Arguments.Count} arguments");

    var element = types.Of(callee.Object).Element!;
    var held = new List<IrStmt>();
    var parts = this.HeldBefore(this.Array(callee.Object), call.Arguments, held);
    // A list of strings, an Array that grows by push, is joined as the array of its elements (#2413).
    if (parts.Type.Kind == IrTypeKind.List)
      parts = ListOp(IrCollectionOp.ListCopyToArray, parts.Type, parts);

    var separator = call.Arguments.Count == 0 ? new IrStrConst(",") : this.Text(call.Arguments[0], "the separator of join");
    IrExpr joined = element.Kind == JsKind.String && !element.IsAbsent ? Str(IrIntrinsicOp.StrJoin, _str, separator, parts)
      : new IrCall(this.Joiner(call, parts.Type, element), _str, [parts, separator]);
    return held.Count == 0 ? joined : new IrBlockValue(new IrBlock(held), joined);
  }

  private readonly Dictionary<string, string> _joiners = [];

  /// <summary>
  /// The function of the module that joins an array of numbers, truth values or BigInts (#2804), ECMA-262 §23.1.3.18: each element
  /// written as ToString writes it, <c>undefined</c> and <c>null</c> as the empty string, the separator between them.
  /// </summary>
  private string Joiner(CallExpression call, IrType array, JsType element) {
    var key = $"{array}|{element.Describe()}|{element.Ir}";
    if (this._joiners.TryGetValue(key, out var name))
      return name;

    // An element the IR holds without its absent values - a null an Array of numbers keeps as a number - would be written as that number.
    if (element.IsAbsent && !array.Element!.IsOptional && !array.Element.IsNullable)
      throw this.Unsupported(call, $"join of {element.Describe()}, of which the array holds no absent value");

    name = this._joiners[key] = $"$join{this._joiners.Count}";
    var (items, separator, text, at, held) = (new IrLocal("a", array), new IrLocal("s", _str), new IrLocal("t", _str), new IrLocal("i", IrType.I32), new IrLocal("e", array.Element!));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr length = array.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [Ref(items)]) : new IrArrayLength(Ref(items));
    IrExpr written;
    if (element.IsAbsent) {
      var present = new Typed(held.Type.IsOptional ? new IrUnwrap(Ref(held)) { IsTested = true } : Ref(held), element.Present);
      written = new IrConditional(held.Type.IsOptional ? new IrIsNone(Ref(held)) : new IrIsNull(Ref(held)), new IrStrConst(""), this.Written(present, call, "an element of join"));
    } else {
      written = this.Written(new Typed(Read(Ref(held)), element), call, "an element of join");
    }

    this.Callbacks.Add(new IrFunction(name, false, _str, [items, separator], [text, at, held], new IrBlock([
      new IrDeclare(text, new IrStrConst("")),
      new IrDeclare(at, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(at), length), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Greater, Ref(at), I32(0)), new IrBlock([new IrAssign(text, Str(IrIntrinsicOp.StrConcat, _str, Ref(text), Ref(separator)))]), null),
        new IrDeclare(held, new IrArrayLoad(Ref(items), Ref(at))),
        new IrAssign(text, Str(IrIntrinsicOp.StrConcat, _str, Ref(text), written)),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, Ref(at), I32(1)))
      ])),
      new IrReturn(Ref(text))
    ])));
    return name;
  }

  /// <summary><c>String.fromCharCode</c>: each argument through ToUint16, a spread one each of its elements (#1400), the code units joined.</summary>
  private IrExpr FromCharCode(CallExpression call) {
    var units = call.Arguments.Select(argument => argument is SpreadElement spread
      ? this.CharCodes(spread.Argument)
      : (IrExpr)Str(IrIntrinsicOp.StrFromCodeUnit, _str, new IrConvert(IrType.U16, this.Uint32(argument)))).ToList();
    return units.Count switch {
      0 => new IrStrConst(""),
      1 => units[0],
      _ => Str(IrIntrinsicOp.StrConcat, _str, [.. units])
    };
  }

  /// <summary>
  /// <c>for (const ch of s)</c>: a loop over the code points of the string, each a string of one code
  /// unit or of a pair of surrogates. The position moves on before the body runs, so that a
  /// <c>continue</c> goes on with the next code point.
  /// </summary>
  private IrBlock ForOf(ForOfStatement loop) {
    if (loop.Left is not VariableDeclaration { Declarations: [{ Id: Identifier { Name: var name } id }] } || this._model.Bindings.GetValueOrDefault(id) is not Variable variable)
      throw this.Unsupported(loop.Left, "a for...of that does not declare one variable");

    if (types.Of(loop.Right) is { Kind: JsKind.Array, IsPlain: false })
      return this.ElementsOf(loop, name, variable);

    if (types.Of(loop.Right).Kind != JsKind.String)
      throw this.Unsupported(loop.Right, $"a for...of over {types.Of(loop.Right).Describe()}");

    var statements = new List<IrStmt>();
    var text = this.Once(this.Expression(loop.Right), statements);
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    statements.Add(new IrDeclare(at, I32(0)));
    var width = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(width);
    var local = new IrLocal(name, _str);
    variable.Local = local;
    this._locals.Add(local);
    var before = this._assigned;
    var body = this.Body(loop.Body);
    this._assigned = before;
    IrStmt[] pass = [
      new IrDeclare(width, Str(IrIntrinsicOp.StrNextCodePoint, IrType.I32, text, new IrLocalRef(at))),
      new IrDeclare(local, Str(IrIntrinsicOp.StrSubstring, _str, text, new IrLocalRef(at), new IrLocalRef(width))),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrLocalRef(width)))
    ];
    statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), Str(IrIntrinsicOp.StrLength, IrType.I32, text)), new IrBlock([.. pass, .. body.Statements])));
    return new IrBlock(statements);
  }

}
