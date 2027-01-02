using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>null</c> and <c>undefined</c>: a scalar that an absent value may reach is an optional value of
/// the IR, a reference is <c>null</c>. JavaScript's own meaning stays: an operator that computes with
/// a value that may be absent takes <c>null</c> as 0 and <c>undefined</c> as a NaN (ECMA-262 §7.1.4,
/// <c>ToNumber</c>), written out as a coalesce - never C#'s lifting. <c>== null</c> tests both absent
/// values; <c>=== null</c> and <c>=== undefined</c> tell them apart. A number or a truth value both
/// reach is an optional of both missing values (#2029), which says which one it holds.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The missing values of a place both <c>null</c> and <c>undefined</c> reach.</summary>
  private const IrMissing BothAbsent = IrMissing.Null | IrMissing.Undefined;

  /// <summary>Whether an IR type is an optional both absent values reach (#2029).</summary>
  private static bool HoldsBoth(IrType type) => type.IsOptional && type.Missing == BothAbsent;

  /// <summary>The none of an optional type for an absent value: <c>undefined</c> where the type holds it and the value is undefined, its one missing value otherwise.</summary>
  private static IrNone None(IrType type, bool undefined)
    => new(type) { Missing = undefined && (type.Missing & IrMissing.Undefined) != 0 ? IrMissing.Undefined : IrMissings.First(type.Missing) };

  /// <summary>Whether the absent value of a type is <c>undefined</c>: where nothing else absent reaches it.</summary>
  private static bool IsUndefined(JsType type) => type.MayBeUndefined && !type.MayBeNull;

  /// <summary>A test for <c>null</c> alone of an optional both reach.</summary>
  private static IrIsNone IsNull(IrExpr value) => new(value) { Missing = IrMissing.Null };

  /// <summary>The temporaries an operand evaluated once is assigned to, declared at the start of the function being lowered.</summary>
  private readonly List<IrLocal> _bound = [];

  /// <summary>The absent value as the source spells it - <c>null</c>, <c>undefined</c>, <c>void 0</c> - before it has the type of its place.</summary>
  private static IrNull AbsentValue => new(IrType.Void);

  /// <summary>An operand that is read more than once, evaluated once: as it is when that is the same, otherwise through a temporary.</summary>
  private (IrExpr First, IrExpr Again) Bound(IrExpr value) {
    if (value is IrLocalRef or IrConst or IrNone or IrNull)
      return (value, value);

    var temporary = new IrLocal($"$t{this._locals.Count}", value.Type);
    this._locals.Add(temporary);
    this._bound.Add(temporary);
    return (new IrBind(temporary, value), new IrLocalRef(temporary));
  }

  /// <summary>The declarations of the temporaries of the function lowered last, which go in front of its body.</summary>
  private List<IrStmt> TakeBound() {
    var declarations = this._bound.Select(local => (IrStmt)new IrDeclare(local, null)).ToList();
    this._bound.Clear();
    return declarations;
  }

  /// <summary>
  /// The end of a part of a string, an array or a view: ECMA-262 takes the length for one that is <c>undefined</c> (§22.1.3.22, §23.1.3.28,
  /// §23.2.3.27, #4800), which is what an infinity is clamped to. <c>null</c> is the 0 ToNumber makes of it.
  /// </summary>
  private Typed End(Node node) {
    var infinity = new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.PositiveInfinity));
    if (types.Names.IsAbsentLiteral(node) && node is not NullLiteral)
      return new Typed(infinity, JsType.F64);

    var value = this.Evaluate(node);
    if (value.Type is not { Kind: JsKind.Number, MayBeUndefined: true } || !value.Expr.Type.IsOptional || value.Expr is IrLocalRef { Local: var tested } && this._present.Contains(tested))
      return value;

    // An end that may be null and undefined alike, which the optional does not tell apart, is refused as any number of it is.
    if (value.Type.MayBeNull && !HoldsBoth(value.Expr.Type))
      return this.Present(value, node);

    if (!value.Type.MayBeNull && value.Expr.Type.Underlying == IrType.F64)
      return new Typed(new IrCoalesce(value.Expr, infinity), JsType.F64);

    var (held, again) = this.Bound(value.Expr);
    IrExpr present = new IrUnwrap(again) { IsTested = true };
    if (present.Type != IrType.F64)
      present = new IrConvert(IrType.F64, present);

    if (!value.Type.MayBeNull)
      return new Typed(new IrConditional(new IrIsNone(held), infinity, present), JsType.F64);

    return new Typed(new IrConditional(IsNull(held), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 0)), new IrConditional(new IrIsNone(again), infinity, present)), JsType.F64);
  }

  /// <summary>
  /// A value an operator computes with, which ToNumber makes of an absent one: <c>null</c> is 0,
  /// <c>undefined</c> a NaN. A value both may be is refused: the IR does not know which one it is.
  /// </summary>
  private Typed Present(Typed value, Node node) {
    if (!value.Expr.Type.IsOptional)
      return value;

    if (value.Expr is IrLocalRef { Local: var local } && this._present.Contains(local))
      return new Typed(new IrUnwrap(value.Expr) { IsTested = true }, value.Type.Present);

    var underlying = value.Expr.Type.Underlying!;
    if (value.Type.MayBeNull && value.Type.MayBeUndefined) {
      if (!HoldsBoth(value.Expr.Type) || !(underlying.IsNumeric || underlying == IrType.Bool) || value.Type.Kind == JsKind.BigInt)
        throw this.Unsupported(node, $"{types.Text(node)} as a number, which may be null or undefined");

      // ToBoolean makes false of both; ToNumber 0 of null and a NaN of undefined (#2029).
      if (underlying == IrType.Bool)
        return new Typed(new IrCoalesce(value.Expr, new IrConst(IrType.Bool, 0)), value.Type.Present);

      var (held, test) = this.Bound(value.Expr);
      IrExpr present = new IrUnwrap(test) { IsTested = true };
      if (underlying != IrType.F64)
        present = new IrConvert(IrType.F64, present);

      return new Typed(new IrConditional(IsNull(held), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 0)),
        new IrConditional(new IrIsNone(test), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN)), present)), JsType.F64);
    }

    // Of an arbitrary-precision integer the zero is its own constant (#2996).
    if (value.Type.MayBeNull)
      return new Typed(new IrCoalesce(value.Expr, underlying.IsBigInt ? new IrBigConst(0) : new IrConst(underlying, 0)), value.Type.Present);

    // undefined is a NaN, which no BigInt is (#2850).
    if (underlying.IsBigInt)
      throw this.Unsupported(node, $"{types.Text(node)} as a number, which may be undefined");

    // An integer an optional key of a typedef states (#1409) is a double here, a NaN where it is undefined.
    if (underlying.IsNumeric && underlying != IrType.F64) {
      var (first, again) = this.Bound(value.Expr);
      var number = new IrConvert(IrType.F64, new IrUnwrap(again) { IsTested = true });
      return new Typed(new IrConditional(new IrIsNone(first), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN)), number), JsType.F64);
    }

    // undefined is a NaN, and a truth value false; a number undefined reaches is a double.
    IrExpr fallback = underlying == IrType.Bool ? new IrConst(IrType.Bool, 0) : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN));
    return new Typed(new IrCoalesce(value.Expr, fallback), value.Type.Present);
  }

  /// <summary>
  /// A value in an optional type or out of one: a value made optional, an absent one none, an
  /// optional value of another type converted where it holds one, and an optional value where a
  /// value is expected as ToNumber makes it one; <see langword="null"/> where neither type is optional.
  /// </summary>
  private IrExpr? ToOptional(Typed value, IrType type, Node node) {
    var from = value.Expr.Type;
    if (value.Expr is IrNull { Type.Kind: IrTypeKind.Void })
      return type.IsOptional ? None(type, IsUndefined(value.Type)) : type.IsNullable ? new IrNull(type) : throw this.Unsupported(node, types.Text(node));

    if (from == type)
      return null;

    if (!type.IsOptional)
      return from.IsOptional ? this.To(this.Present(value, node), type, node) : null;

    // A reference that may be null - a typed array where an optional memory is expected (#2848) - is none where it is null.
    if (!from.IsOptional && from.IsNullable && value.Type.IsAbsent && !type.Underlying!.IsNullable) {
      var (reference, read) = this.Bound(value.Expr);
      return new IrConditional(new IrIsNull(reference), None(type, IsUndefined(value.Type)),
        new IrSome(this.To(new Typed(read, value.Type.Present), type.Underlying!, node), type.Missing));
    }

    if (!from.IsOptional)
      return new IrSome(this.To(value with { Type = value.Type.Present }, type.Underlying!, node), type.Missing);

    var (first, again) = this.Bound(value.Expr);
    var held = new Typed(new IrUnwrap(again) { IsTested = true }, value.Type.Present);
    // An optional of both keeps which one it holds; one of a single absent value is the one its type says.
    var none = HoldsBoth(from) && HoldsBoth(type) ? new IrConditional(IsNull(again), None(type, false), None(type, true)) : (IrExpr)None(type, IsUndefined(value.Type));
    return new IrConditional(new IrIsNone(first), none, new IrSome(this.To(held, type.Underlying!, node), type.Missing));
  }

  /// <summary>The variable a strict comparison of an operator with an absent value tests, and that value; <see langword="null"/> for anything else.</summary>
  private (Identifier Variable, Node Absent)? AbsentOperand(Expression test, Operator strict) {
    if (test is not BinaryExpression { Left: var first, Right: var second } compared || compared.Operator != strict)
      return null;

    var names = types.Names;
    return (first, second) switch {
      (Identifier variable, _) when names.IsAbsentLiteral(second) && !names.IsAbsentLiteral(variable) => (variable, second),
      (_, Identifier variable) when names.IsAbsentLiteral(first) && !names.IsAbsentLiteral(variable) => (variable, first),
      _ => null
    };
  }

  /// <summary>
  /// Whether a node is a parameter JSDoc states as a string, an array or an object that its function compares with <c>null</c> or
  /// <c>undefined</c> (#2818): a caller may pass it as either, which the IR holds as the one null of its type, so the test is one for
  /// that null and never folded.
  /// </summary>
  private bool TakenAsNull(Node node)
    => node is Identifier && this._model.Bindings.GetValueOrDefault(node) is Variable { IsParameter: true, Declared: not null, ComparedWithAbsent: true } parameter
      // Where a call leaves it out, undefined itself reaches it, which a place that holds both absent values tells from null (#2828).
      && !(parameter.IsLeftOut && parameter.Local is { } local && HoldsBoth(local.Type))
      && parameter.Declared.Ir is { IsNullable: true };

  /// <summary>
  /// Whether the function lowered tests a variable strictly for <c>null</c> and strictly for <c>undefined</c> other than as the two
  /// halves of one loose test, <c>x === null || x === undefined</c> (#2864): then it tells the two apart.
  /// </summary>
  private bool TellsApart(Variable variable) {
    var (forNull, forUndefined) = (false, false);
    void Visit(Node node) {
      if (node is LogicalExpression logical && this.BothAbsentTest(logical, variable))
        return;

      if (node is BinaryExpression { Operator: Operator.StrictEquality or Operator.StrictInequality, Left: var first, Right: var second }) {
        var (tested, absent) = types.Names.IsAbsentLiteral(second) ? (first, second) : (second, first);
        if (tested is Identifier && this._model.Bindings.GetValueOrDefault(tested) == variable && types.Names.IsAbsentLiteral(absent)) {
          forNull |= absent is NullLiteral;
          forUndefined |= absent is not NullLiteral;
        }
      }

      foreach (var child in node.ChildNodes)
        Visit(child);
    }

    Visit(this._model.Candidate.Function.Body);
    return forNull && forUndefined;
  }

  /// <summary>Whether a logical expression is the loose test of a variable spelt as two strict ones (#2864).</summary>
  private bool BothAbsentTest(LogicalExpression logical, Variable variable) {
    Operator? strict = logical.Operator switch { Operator.LogicalOr => Operator.StrictEquality, Operator.LogicalAnd => Operator.StrictInequality, _ => null };
    return strict is { } op && this.AbsentOperand(logical.Left, op) is { } left && this.AbsentOperand(logical.Right, op) is { } right
      && this._model.Bindings.GetValueOrDefault(left.Variable) == variable && this._model.Bindings.GetValueOrDefault(right.Variable) == variable
      && left.Absent is NullLiteral != right.Absent is NullLiteral;
  }

  /// <summary>
  /// <c>x == null</c>, <c>x === undefined</c> and their negations. The loose test takes both absent
  /// values; a strict one tells them apart, which is refused for a place both reach. A strict test for
  /// the absent value that never reaches the place is false.
  /// </summary>
  private IrExpr? AbsentTest(Operator op, Node left, Node right) {
    if (op is not (Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality))
      return null;

    var names = types.Names;
    var (literal, other) = names.IsAbsentLiteral(right) ? (right, left) : names.IsAbsentLiteral(left) ? (left, right) : (null, null);
    if (literal is null || other is null)
      return null;

    var strict = op is Operator.StrictEquality or Operator.StrictInequality;
    var type = types.Of(other);
    // Two objects, or one and null, compare by identity, as the classes do; a variant by its tag, as the table does (#1989).
    if (type.IsDynamic || (strict && type.Kind == JsKind.Object))
      return null;

    var equal = op is Operator.Equality or Operator.StrictEquality;
    if (strict && type.MayBeNull && type.MayBeUndefined && !(type.Ir is { } both && HoldsBoth(both)))
      throw this.Refuse(other, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(other)}' holds both null and undefined, and the program tells them apart");

    // An optional parameter may be undefined, so a test for null alone tells the two apart, as one for undefined does where a call
    // passes null (#2936); both together are one test (EitherAbsent).
    var isNull = literal is NullLiteral;
    if (strict && this.TakenAsNull(other) && (isNull || type.MayBeNull) && this._model.Bindings[other] is Variable { Declared.MayBeUndefined: true })
      throw this.Refuse(other, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(other)}' may be null or undefined, and the program tells them apart");
    // The value of this.a = null is null, whatever the field holds (#3711).
    if (this.NullStores(other) is { } stores)
      return new IrBlockValue(stores, new IrConst(IrType.Bool, (!strict || isNull) == equal ? 1 : 0));

    var value = this.Expression(other);
    if (TestsClass(value))
      throw this.Unsupported(other, $"a test for null or undefined of {types.Text(other)}, which only some of the classes below declare");

    IrExpr test;
    if (this.TakenAsNull(other) && value.Type.IsNullable) {
      // A stated reference its function tests for null or undefined takes either from a caller, and holds both as its null (#2818),
      // unless strict tests of both tell them apart, which one null cannot (#2864).
      if (strict && this.TellsApart((Variable)this._model.Bindings[other]))
        throw this.Refuse(other, JavaScriptFrontend.MixedKindsDescriptor, $"'{types.Text(other)}' holds both null and undefined, and the program tells them apart");

      test = new IrIsNull(value);
    } else if (value is IrNull { Type.Kind: IrTypeKind.Void })
      // null == undefined; null === undefined is not.
      test = new IrConst(IrType.Bool, !strict || (other is NullLiteral) == isNull ? 1 : 0);
    else if (value.Type.IsOptional)
      test = strict && !(isNull ? type.MayBeNull : type.MayBeUndefined) ? this.Never(value, other)
        : new IrIsNone(value) { Missing = strict && HoldsBoth(value.Type) ? (isNull ? IrMissing.Null : IrMissing.Undefined) : IrMissing.None };
    else if (value.Type.IsString || value.Type.IsList)
      // A string tells which absent value reaches it as a number does (#1370), and so does a list (#1403).
      test = (strict && !(isNull ? type.MayBeNull : type.MayBeUndefined)) || (value.Type.IsList && !type.IsAbsent) ? this.Never(value, other) : new IrIsNull(value);
    else if (value.Type.IsArray && strict && (isNull ? !type.MayBeNull && type.MayBeUndefined : !type.MayBeUndefined))
      // An array is null where it is absent - JSDoc's T[] admits null, and a test vector's input: null is no input left
      // out - so it is undefined only where the program shows it, and null then only where it may be that too (#1365).
      test = this.Never(value, other);
    else if (value.Type.IsNullable)
      test = new IrIsNull(value);
    else
      test = this.Never(value, other);

    return equal ? test : new IrUnary(IrUnaryOp.LogicalNot, test);
  }

  /// <summary>
  /// <c>a === b</c>, <c>a !== b</c>, <c>==</c> and <c>!=</c> of an optional truth value or integer and a value
  /// that is never absent (#1409): an absent value equals no value of these kinds - <c>undefined !== false</c>,
  /// <c>null != 0</c> - so it is unequal, and a present one is compared as it is. The optional operand is
  /// evaluated once and first; the other one only where it is present, so it may have no effect. <see langword="null"/> for any
  /// other comparison.
  /// </summary>
  private IrExpr? AbsentOperandEquality(Operator op, Node left, Node right, IrType operand) {
    var (a, b) = (types.Of(left), types.Of(right));
    if (op is not (Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality) || a.IsAbsent == b.IsAbsent)
      return null;

    var (absent, present) = a.IsAbsent ? (left, right) : (right, left);
    if (types.Of(absent).Ir is not { IsOptional: true })
      return null;

    var value = this.Evaluate(absent);
    var (first, again) = this.Bound(value.Expr);
    var other = this.To(this.Evaluate(present), operand, present);
    // The absent operand is tested first, and the other one is evaluated only where it is present.
    if (!IrShapeFree(other))
      throw this.Unsupported(present, $"a comparison with {types.Text(absent)}, which may be absent, of an operand with an effect");

    var held = this.To(new Typed(new IrUnwrap(again) { IsTested = true }, value.Type.Present), operand, absent);
    var compared = absent == left ? new IrBinary(Operation(op), held, other) : new IrBinary(Operation(op), other, held);
    var unequal = new IrConst(IrType.Bool, op is Operator.Inequality or Operator.StrictInequality ? 1 : 0);
    return new IrConditional(new IrIsNone(first), unequal, compared);
  }

  /// <summary>The test of a value the absent value it is compared with never reaches: false, where nothing else happens in it.</summary>
  private IrConst Never(IrExpr value, Node node)
    => IrShapeFree(value) ? new IrConst(IrType.Bool, 0) : throw this.Unsupported(node, $"a test for null or undefined of {types.Text(node)}, which is never either");

  /// <summary>
  /// Whether a value is read as the class its object is, chosen by a test, and casts to the last class rather than read undefined
  /// (#3556): an object of none of the classes reads undefined in JavaScript, so what the kind of the value alone would decide - a
  /// test for undefined, typeof, Array.isArray - is not decided. A read that gives undefined after the tests, where the file makes
  /// such an object (#2931), decides it.
  /// </summary>
  private static bool TestsClass(IrExpr value) => IrTree.Nodes(value).Any(node => node is IrConditional chosen && Casts(chosen));

  /// <summary>
  /// Whether a value reads further through a read chosen by a class test (#2931, #3556): <c>b.k.length</c>, which throws where the
  /// object reads <c>b.k</c> as undefined, so that typeof cannot tell its kind without the read.
  /// </summary>
  private static bool ReadsThroughClassTest(IrExpr value) {
    var chain = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    for (var link = value is IrBlockValue { Value: { } given } ? given : value; link is IrConditional step; link = step.WhenFalse)
      chain.Add(step);
    return IrTree.Nodes(value).Any(node => node is IrConditional chosen && !chain.Contains(chosen) && IrTree.Nodes(chosen.Condition).Any(test => test is IrTypeTest));
  }

  /// <summary>Whether a chain of class tests ends in a read of the last class rather than in an absent value.</summary>
  private static bool Casts(IrConditional chosen)
    => IrTree.Nodes(chosen.Condition).Any(node => node is IrTypeTest)
      && (chosen.WhenFalse is IrConditional next ? Casts(next) : chosen.WhenFalse is not (IrNone or IrNull));

  private static bool IrShapeFree(IrExpr value) => IrTree.Nodes(value).All(node => node is not (IrCall or IrStep or IrBind or IrNew or IrMethodCall));

  /// <summary>
  /// <c>a ?? b</c>: <c>a</c> where it is present, otherwise <c>b</c>, which is evaluated only then. Of a
  /// value never absent it is that value; of a reference the reference unless it is <c>null</c>.
  /// </summary>
  private IrExpr Coalesce(LogicalExpression logical) {
    if (types.Of(logical).Ir is not { IsStorable: true } type) {
      this.Expression(logical.Left);
      this.Expression(logical.Right);
      throw this.Unsupported(logical, $"?? on {types.Of(logical.Left).Describe()} and {types.Of(logical.Right).Describe()}");
    }

    var left = this.Evaluate(logical.Left);
    if (left.Expr is IrNull { Type.Kind: IrTypeKind.Void })
      return this.Value(logical.Right, type);

    // A variant is absent where it holds null or undefined, which its tag tells (#2062).
    if (left.Expr.Type == IrType.Variant) {
      var (held, read) = this.Bound(left.Expr);
      IrExpr Is(IrExpr value, IrVariantTag tag) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(value), new IrConst(IrType.I32, (int)tag));
      var absent = new IrBinary(IrBinaryOp.LogicalOr, Is(held, IrVariantTag.Null), Is(read, IrVariantTag.Undefined));
      return new IrConditional(absent, this.Value(logical.Right, type), this.To(left with { Expr = read }, type, logical.Left));
    }

    if (left.Expr.Type.IsOptional) {
      var optional = type.IsOptional ? type : IrType.Optional(type);
      var value = this.ToOptional(left, optional, logical.Left) ?? left.Expr;
      return new IrCoalesce(value, this.Value(logical.Right, type));
    }

    if (!left.Expr.Type.IsNullable)
      return this.To(left, type, logical.Left);

    var (first, again) = this.Bound(this.To(left, type, logical.Left));
    return new IrConditional(new IrIsNull(first), this.Value(logical.Right, type), again);
  }

  /// <summary>
  /// <c>a?.length</c> and <c>o?.f</c>: <c>undefined</c> where <c>a</c> is absent, otherwise the member,
  /// with <c>a</c> evaluated once. A computed key or a call in the chain is refused.
  /// </summary>
  private IrExpr Chain(ChainExpression chain) {
    if (chain.Expression is not MemberExpression { Optional: true, Computed: false } member || member.Object is ChainExpression)
      throw this.Unsupported(chain, chain.Expression is MemberExpression { Computed: true } ? "obj?.[key], an optional chain with a computed key" : "an optional chain other than a?.b");

    if (types.Of(chain).Ir is not { IsStorable: true } type)
      throw this.Unsupported(chain, $"?. on {types.Of(member.Object).Describe()}");

    var receiver = this.Evaluate(member.Object);
    if (!receiver.Expr.Type.IsNullable)
      throw this.Unsupported(chain, $"?. on {receiver.Type.Describe()}");

    var (first, again) = this.Bound(receiver.Expr);
    this._substitutes[member.Object] = again;
    try {
      var read = new Typed(this.Expression(member), types.Of(member));
      var absent = type.IsOptional ? (IrExpr)None(type, true) : new IrNull(type);
      return new IrConditional(new IrIsNull(first), absent, this.ToOptional(read, type, member) ?? this.To(read, type, member));
    } finally {
      this._substitutes.Remove(member.Object);
    }
  }

  /// <summary><c>x ??= v;</c> of a variable: <c>v</c> is assigned only where <c>x</c> is absent; nothing where it never is.</summary>
  private bool CoalescingAssignment(AssignmentExpression assignment, List<IrStmt> into) {
    if (assignment.Operator != Operator.NullishCoalescingAssignment)
      return false;

    if (assignment.Left is not Identifier target || this._model.Bindings.GetValueOrDefault(target) is not Variable { IsConstant: false } variable)
      throw this.Unsupported(assignment, "??= of anything but a variable");

    var place = Read(variable);
    if (!(place.Type.IsOptional || place.Type.IsNullable))
      return true;

    var value = this.Value(assignment.Right, place.Type);
    into.Add(new IrIf(place.Type.IsOptional ? new IrIsNone(place) : new IrIsNull(place), new IrBlock([Write(variable, value)]), null));
    return true;
  }

  /// <summary>The arguments a call leaves out: the default of a parameter that has one, <c>undefined</c> for each that may be absent, or the reason the call is refused.</summary>
  private IEnumerable<IrExpr> Missing(Node call, FunctionModel target, int given) {
    foreach (var parameter in target.Parameters.Skip(given)) {
      var type = parameter.Parameter?.Type ?? this.Storable(parameter.Entry, call);
      yield return parameter.Default is { } value ? this.Value(value, type)
        : type.IsOptional ? None(type, true) : type.IsNullable ? new IrNull(type)
        : throw this.Unsupported(call, $"a call of {target.Candidate.Name} with {given} arguments for {target.Parameters.Count} parameters");
    }
  }

  /// <summary>The variables a test has proven present where they are read: in a branch, behind a <c>&amp;&amp;</c> or a <c>||</c>.</summary>
  private readonly HashSet<IrLocal> _present = [];

  /// <summary>
  /// The variable a test of <c>x == null</c>, <c>x != null</c> or a strict one proves present where it
  /// is true and where it is false; <see langword="null"/> for a side it proves nothing for. No test proves
  /// anything of a variable a closure assigns, which any call after the test may run.
  /// </summary>
  private (IrLocal? WhenTrue, IrLocal? WhenFalse) Narrowed(Node test) {
    if (test is not BinaryExpression { Operator: Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality } compared)
      return (null, null);

    var names = types.Names;
    var (literal, other) = names.IsAbsentLiteral(compared.Right) ? (compared.Right, compared.Left) : names.IsAbsentLiteral(compared.Left) ? (compared.Left, compared.Right) : (null, null);
    if (other is not Identifier identifier || this._model.Bindings.GetValueOrDefault(identifier) is not Variable { Local: { Type.IsOptional: true } local, IsGlobal: false } variable
        || this.WrittenByClosure(variable))
      return (null, null);

    // A strict test for one absent value proves nothing where both may reach, or where only the other one does.
    var equal = compared.Operator is Operator.Equality or Operator.StrictEquality;
    var type = types.Of(identifier);
    if (compared.Operator is Operator.StrictEquality or Operator.StrictInequality
        && (HoldsBoth(local.Type) || !(literal is NullLiteral ? type.MayBeNull : type.MayBeUndefined) && !this.TakenAsNull(identifier)))
      return (null, null);

    return equal ? (null, local) : (local, null);
  }

  /// <summary>Whether a part of the source assigns or steps a variable, by itself, in a pattern or as the variable of a loop.</summary>
  private static bool Assigns(Node part, IrLocal variable) {
    bool Names(Node place) => place is Identifier { Name: var name } && name == variable.Name
      || place is ArrayPattern or ObjectPattern && Contains(place, node => node is Identifier { Name: var bound } && bound == variable.Name);
    return Contains(part, node => node switch {
      AssignmentExpression assignment => Names(assignment.Left),
      UpdateExpression step => Names(step.Argument),
      ForOfStatement loop => Names(loop.Left),
      ForInStatement loop => Names(loop.Left),
      _ => false
    });
  }

  /// <summary>Whether a function inside the one that declares a variable, at any depth, assigns or steps it (#2850).</summary>
  private bool WrittenByClosure(Variable variable) {
    var outermost = this._model;
    while (outermost.Candidate.Parent is { } parent)
      outermost = parent;

    bool Writes(FunctionModel model) => !model.Locals.Contains(variable) && !model.Parameters.Contains(variable)
      && model.Flows.Exists(flow => flow.Target == variable && flow.Kind is FlowKind.Assign or FlowKind.Compound or FlowKind.Step);
    bool Within(FunctionModel model) => Writes(model) || model.Nested.Values.Any(nested => Within(types.ModelOf(nested)));
    return Within(outermost);
  }

  /// <summary>Lowers a part with a variable proven present in it, unless the part assigns the variable.</summary>
  private T Within<T>(IrLocal? present, Node part, System.Func<T> lower) {
    if (present is null || this._present.Contains(present) || Assigns(part, present))
      return lower();

    this._present.Add(present);
    try {
      return lower();
    } finally {
      this._present.Remove(present);
    }
  }

  /// <summary>How the source spells the absent result of a function: undefined where nothing but undefined reaches it.</summary>
  private static IrAbsent AbsentResult(FunctionModel model) => model.Result.MayBeUndefined && !model.Result.MayBeNull ? IrAbsent.Undefined : IrAbsent.Null;

}
