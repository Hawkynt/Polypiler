using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>A lowered expression and what the inference proved about its values.</summary>
  /// <param name="Expr">The IR that computes the value.</param>
  /// <param name="Type">The type of the value, which can be narrower than the type the IR computes it in.</param>
  private readonly record struct Typed(IrExpr Expr, JsType Type);

  /// <summary>The operands whose union is being lowered before the member an operator takes of it (#3015).</summary>
  private readonly HashSet<Node> _taking = [];

  private Typed Evaluate(Node node, Coercion coercion = Coercion.None) {
    var expression = this.Expression(node, coercion);
    var type = types.Of(node, coercion);
    // An operator that always throws, as one on a BigInt and a Number does (#2755), gives no value: to what reads it, a Number.
    return new(expression, type.Kind == JsKind.Unknown && this.Throws(expression) is not null ? JsType.F64 : type);
  }

  /// <summary>Lowers an expression where the given coercion is applied to its value.</summary>
  private IrExpr Expression(Node node, Coercion coercion = Coercion.None) {
    // The operand behind a BigInt or a Number: node evaluates it before it throws the TypeError of the first (#3015).
    if (this._mismatches.Remove(node, out var mismatch))
      return this.ThenChecked(this.Expression(node, coercion), mismatch);

    // An operand that is a BigInt or a Number is the member an operator takes of it (#3015), node's TypeError where it holds the other.
    // What a compound assignment reads is a substitute, of the union as well.
    if (types.PartAt(node) is { Ir: { } taken } && this._taking.Add(node))
      try {
        var whole = this.Expression(node, coercion);
        var operand = new Typed(whole, JsType.Of(whole.Type));
        return !whole.Type.IsUnion ? whole
          : this._followers.Remove(node, out var follower) ? this.FromUnionBefore(operand, taken, node, follower)
          : this.FromUnion(operand, taken, node);
      } finally {
        this._taking.Remove(node);
      }

    if (this._substitutes.TryGetValue(node, out var substitute))
      return substitute;

    // An element read before a helper stores another kind into the Array (#4159).
    if (node is MemberExpression { Computed: true } early && this.StringBefore(early) is { } still)
      return still;

    // A write to an Array that may be frozen throws, or is refused (#3477).
    if (this.FrozenWrite(node) is { } frozen)
      return frozen;

    if (node is AssignmentExpression { Right: AssignmentExpression } chained)
      this.FrozenChain(chained);

    // The key of a key loop is the constant of the key being written out; a test of it against a literal is decided (#1373).
    if (this.KeyOf(node) is { } key)
      return new IrStrConst(key);

    if (this.IncludesKey(node) is { } included)
      return included;

    if (node is MemberExpression keyedMember && this.KeyedMember(keyedMember) is { } keyed)
      return keyed;

    if (this.KeysValue(node) is { } keys)
      return keys;

    if (this.RegexExpression(node) is { } matched)
      return matched;
    if (this.StringExpression(node) is { } text)
      return text;
    if (this.NumberTextExpression(node) is { } converted)
      return converted;

    if (this.Instance(node) is { } instance)
      return instance;

    if (this.ArrayCallback(node) is { } called)
      return called;

    if (this.ListExpression(node) is { } listed)
      return listed;

    switch (node) {
      case NumericLiteral literal:
        return Number(literal.Value);
      case BigIntLiteral literal:
        return BigNumber(literal.Value);
      case BooleanLiteral literal:
        return new IrConst(IrType.Bool, literal.Value ? 1 : 0);
      case Literal literal:
        throw this.Unsupported(literal, literal.Raw);
      case Identifier identifier:
        return this.Name(identifier);
      case UpdateExpression step:
        return this.StepValue(step);
      case UnaryExpression unary:
        return this.Unary(unary, coercion);
      case LogicalExpression logical:
        return this.Logical(logical);
      case BinaryExpression binary:
        return this.Binary(binary.Operator, binary.Left, binary.Right, coercion, binary).Expr;
      // The branch a specialisation's test of its own parameter rules out is not lowered, nor the test (#4759).
      case ConditionalExpression when this._model.Chosen(node) is { } chosen:
        return this.Expression(chosen, coercion);
      case ConditionalExpression choice:
        return this.Conditional(choice);
      case MemberExpression member:
        return this.FunctionValue(member) ?? this.Member(member);
      case CallExpression call:
        return this.Call(call);
      case AwaitExpression awaited:
        return this.Await(awaited);
      case NewExpression creation:
        return this.New(creation, types.Of(creation).Ir!);
      case ArrayExpression literal:
        return this.ArrayLiteral(literal, types.Of(literal).Ir!.Element!);
      case ArrowFunctionExpression or FunctionExpression when this._model.Nested.TryGetValue(node, out var nested):
        return this.Lambda(nested);
      case ObjectExpression literal when types.Of(literal) is { Kind: JsKind.Object, Class.RecordKeys: not null } made:
        return this.RecordObject(literal, made.Class!);
      case ObjectExpression literal when types.Of(literal).Kind == JsKind.Record:
        return this.ObjectLiteral(literal, types.Of(literal).Ir!);
      case ObjectExpression literal:
        // A literal the inference gave no type has a property the subset does not take, or a key twice.
        return this.ObjectLiteral(literal, IrType.Void);
      case ChainExpression chain:
        return this.Chain(chain);
      case AssignmentExpression { Left: Identifier target } assignment when this._model.Bindings.GetValueOrDefault(target) is Variable:
        // An assignment inside an expression is its value: the variable as the assignment leaves it (#1994).
        var assigning = new List<IrStmt>();
        this.Assignment(assignment, assigning);
        return new IrBlockValue(new IrBlock(assigning), this.Expression(target));
      case AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression } stored:
        // A store of an element or a field inside an expression yields its right-hand side, evaluated once after the
        // reference it stores into (ECMA-262 §13.15.2, #2681). A null has no type here: the place that takes it, or the test of
        // it, lowers the store itself (#3711).
        if (Binder.AssignsNull(stored))
          throw this.Unsupported(stored, $"the null of {types.Text(stored)} inside an expression");

        var storing = new List<IrStmt>();
        var held = this.Chain(stored, storing);
        return new IrBlockValue(new IrBlock(storing), held);
      case SequenceExpression sequence:
        // The comma: every expression but the last for what it does, the last as the value (#1994).
        var effects = new List<IrStmt>();
        foreach (var part in sequence.Expressions.Take(sequence.Expressions.Count - 1))
          this.Effect(part, effects);

        return new IrBlockValue(new IrBlock(effects), this.Expression(sequence.Expressions[^1], coercion));
      default:
        throw this.Unsupported(node, Describe(node) ?? types.Text(node));
    }
  }

  /// <summary>A number as a constant: an <c>int32</c> when it is one, a <c>uint32</c> when it is one, otherwise a double.</summary>
  private static IrConst Number(double value) {
    var type = JsType.Literal(value).Ir!;
    return new IrConst(type, type == IrType.F64 ? IrOperators.Bits(type, value) : (long)value);
  }

  /// <summary>A <c>BigInt</c> literal: of the 64-bit type that holds it, beyond them an arbitrary-precision constant.</summary>
  private static IrExpr BigNumber(System.Numerics.BigInteger value)
    => JsType.BigLiteral(value).Ir is { IsBigInt: false } type
      ? new IrConst(type, value > long.MaxValue ? (long)(ulong)value : (long)value)
      : new IrBigConst(value);

  /// <summary>The names of the function that stand as the object of a member, by function (#2659).</summary>
  private readonly Dictionary<FunctionModel, HashSet<Node>> _dereferenced = [];

  /// <summary>Whether a name stands as the object of a member, <c>x.k</c> or <c>x[i]</c> but not <c>x?.k</c>, in the function being lowered (#2659).</summary>
  private bool Dereferenced(Identifier identifier) {
    if (!this._dereferenced.TryGetValue(this._model, out var objects)) {
      objects = new HashSet<Node>(ReferenceEqualityComparer.Instance);
      void Collect(Node node) {
        if (node is MemberExpression { Object: Identifier held, Optional: false })
          objects.Add(held);
        foreach (var child in node.ChildNodes)
          Collect(child);
      }

      Collect((Node)this._model.Candidate.Function);
      this._dereferenced[this._model] = objects;
    }

    return objects.Contains(identifier);
  }

  private IrExpr Name(Identifier identifier) {
    switch (this._model.Bindings.GetValueOrDefault(identifier)) {
      case Variable variable when this._views.ContainsKey(variable):
        throw this.Unsupported(identifier, $"the DataView '{identifier.Name}' used other than by its methods get… and set…");
      case Variable variable when this._typedViews.ContainsKey(variable):
        throw this.Unsupported(identifier, $"the typed array '{identifier.Name}' over an ArrayBuffer used other than for its elements and its length");
      case Variable variable:
        // An array or an object read only for a member of it - x.length, x[i], x.m() - throws a TypeError in JavaScript while x
        // is still undefined, as the IR's null it then starts as traps where it is read (#2659); any other read of it is refused.
        if (variable.IsUninitialized && !this._assigned.Contains(variable)) {
          if (!this._unassigned.TryGetValue(variable, out var declared) || !this.Dereferenced(identifier))
            throw this.Refuse(identifier, JavaScriptFrontend.ReadBeforeAssignmentDescriptor, $"'{identifier.Name}' may be read before it is assigned");

          // The declaration, still in the block being built, starts the local as null.
          declared.Into[declared.At] = new IrDeclare(variable.Local!, new IrNull(variable.Local!.Type));
        }

        // A variable of the module whose initializer is refused has no global to read (#2413): the read is refused with it.
        if (variable.IsGlobal && variable.Global is null)
          throw this.Unsupported(identifier, $"the variable {identifier.Name} of the module, whose initializer is refused");

        return Read(variable);
      case ModuleConstant constant:
        // A table never comes here: one that is used as a value is no constant.
        this.Constants.Add(constant);
        return new IrConstRef(constant.Constant);
      case EnumObject named:
        // Only X.A reads an enum object; that is not this.
        throw this.Unsupported(identifier, named.Problem ?? $"the enum object {named.Name} used other than by its members, as X.A");
      default:
        if (types.Names.IsAbsentLiteral(identifier))
          return AbsentValue;

        // Infinity and NaN are properties of the global object no declaration of the file hides (§19.1.1, §19.1.2).
        return this.FunctionValue(identifier)
          ?? (JavaScriptFloatApi.FindConstant(identifier.Name) is { } global ? Number(global.Value) : null)
          ?? throw this.Unsupported(identifier, types.IsGlobal(identifier.Name) && !this._model.IsVar(identifier.Name) ? $"reading the variable {identifier.Name} before its declaration" : identifier.Name);
    }
  }

  /// <summary>
  /// <c>++</c> and <c>--</c> inside an expression. A variable is stepped in doubles and yields the old
  /// or the new value. An array element yields the value from before; the new value is what the
  /// array stores, which is not what JavaScript's prefix form yields, so that form is refused.
  /// </summary>
  private IrExpr StepValue(UpdateExpression step) {
    // A step of a BigInt or a Number adds a one of the kind it holds (#4394).
    var stepping = new List<IrStmt>();
    if (this.StepUnion(step, stepping, true) is { } kept)
      return new IrBlockValue(new IrBlock(stepping), kept);

    if (step.Argument is MemberExpression member && this.FieldStepValue(step, member) is { } field)
      return field;

    // n = list[i]++ reads and writes one element of a list, and yields the number before or after the step (#2537).
    if (step.Argument is MemberExpression { Computed: true } listed && this.ListOf(listed.Object) is { } list) {
      this.Unwrapped(listed.Object, step, JsType.F64);
      if (list.Element == IrType.Variant)
        throw this.Unsupported(step, "a ++ or -- of an element of an Array of variants");

      var steps = new List<IrStmt>();
      var holder = this.Once(this.Expression(listed.Object), steps);
      var at = this.Once(this.ListIndex(listed.Property), steps);
      var old = this.Once(this.Float(new Typed(Read(ListOp(IrCollectionOp.ListGet, list, holder, at)), types.Of(listed)), listed), steps);
      IrExpr Next() => new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, old, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.0)));
      this.AccessesElements = true;
      steps.Add(new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, holder, at, this.To(new Typed(Next(), JsType.F64), list.Element!, step))));
      return new IrBlockValue(new IrBlock(steps), step.Prefix ? Next() : old);
    }

    if (step.Argument is not Identifier target)
      // A prefix step yields the old value plus or minus one as a Number, which a typed array then wraps as it stores (#2679).
      return step.Prefix && types.Of(step.Argument).Kind == JsKind.BigInt ? throw this.Unsupported(step, "a prefix ++ or -- on an element of BigInts inside an expression")
        : step.Prefix
        ? new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, Convert(Read(this.StepElement(step)), IrType.F64), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.0)))
        : Read(this.StepElement(step));

    var read = this.Expression(target);
    if (read.Type == IrType.Variant)
      throw this.Unsupported(step, "a ++ or -- of a variant inside an expression");

    if (this._model.Bindings[target] is not Variable { IsConstant: false } variable)
      throw this.Unsupported(step, $"an assignment to the constant {target.Name}");

    // A variable undefined or null may reach yields the number ToNumber makes of it, before or after the step (#2645).
    if (read.Type.IsOptional) {
      var number = new IrLocal($"$t{this._locals.Count}", IrType.F64);
      this._locals.Add(number);
      var after = this.OptionalStep(step, new IrLocalRef(number), read.Type);
      IrExpr yielded = step.Prefix ? new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, new IrLocalRef(number), new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1))) : new IrLocalRef(number);
      return new IrBlockValue(new IrBlock([new IrDeclare(number, this.Present(new Typed(read, types.Of(target)), step).Expr), Write(variable, after)]), yielded);
    }

    if (!read.Type.IsBigInt && !read.Type.IsInteger)
      return new IrStep(read, step.Operator == Operator.Increment, !step.Prefix, false);

    // A BigInt is stepped by 1n (#2383), a local JSDoc states an integer checked (#2394): the value from before kept aside, the new one written.
    var before = new IrLocal($"$t{this._locals.Count}", read.Type);
    this._locals.Add(before);
    var stepped = read.Type.IsInteger ? this.StatedStep(step, new IrLocalRef(before))
      : new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, new IrLocalRef(before), new IrBigConst(1));
    return new IrBlockValue(new IrBlock([new IrDeclare(before, read), Write(variable, stepped)]), step.Prefix ? Read(variable) : new IrLocalRef(before));
  }

  private IrExpr Unary(UnaryExpression unary, Coercion coercion) {
    var type = types.Of(unary, coercion);
    switch (unary.Operator) {
      case Operator.LogicalNot:
        // Behind an assignment the answer is a constant, and so is its negation (#4918).
        return this.Condition(unary.Argument) switch {
          IrBlockValue { Value: IrConst answer } decided => decided with { Value = new IrConst(IrType.Bool, answer.Value == 0 ? 1 : 0) },
          var condition => new IrUnary(IrUnaryOp.LogicalNot, condition)
        };
      case Operator.Void when unary.Argument is Literal:
        return AbsentValue;
      case Operator.TypeOf:
        return this.TypeOf(unary);
      // ~ and - of a variant that may hold a BigInt: a BigInt of one, a Number of anything else (#4184).
      case Operator.BitwiseNot when type.MayBeBig:
        return this.Helper(JsHelpers.BigBitNot, IrType.Variant, this.Boxed(this.Evaluate(unary.Argument), unary.Argument));
      case Operator.UnaryNegation when type.MayBeBig:
        return this.Helper(JsHelpers.BigNegate, IrType.Variant, this.Boxed(this.Evaluate(unary.Argument), unary.Argument));
      case Operator.BitwiseNot when type.Kind == JsKind.BigInt:
        return new IrUnary(IrUnaryOp.BitNot, this.Big(unary.Argument, coercion, type.Ir!));
      case Operator.BitwiseNot:
        return new IrUnary(IrUnaryOp.BitNot, this.Int32(unary.Argument));
      case Operator.UnaryNegation when unary.Argument is NumericLiteral literal:
        return Number(-literal.Value);
      case Operator.UnaryNegation when unary.Argument is BigIntLiteral literal:
        return BigNumber(-literal.Value);
      case Operator.UnaryNegation when type.Kind == JsKind.BigInt:
        var wide = type.Ir!;
        return wide.IsBigInt ? new IrUnary(IrUnaryOp.Negate, this.Big(unary.Argument, coercion, wide))
          : new IrBinary(IrBinaryOp.Subtract, new IrConst(wide, 0), this.Big(unary.Argument, coercion, wide));
      case Operator.UnaryNegation when type.IsInteger:
        // Under a coercion the negative of a 32-bit integer is 0 - x modulo 2^32.
        return new IrBinary(IrBinaryOp.Subtract, new IrConst(type.Ir!, 0), this.Word(unary.Argument, coercion, type.Ir!));
      case Operator.UnaryNegation:
        return new IrUnary(IrUnaryOp.Negate, this.Float(unary.Argument));
      case Operator.UnaryPlus:
        var operand = this.Evaluate(unary.Argument);
        return operand.Type.Kind == JsKind.Number ? operand.Expr
          : operand.Type.IsVariantable ? this.Float(operand, unary.Argument)
          : throw this.Unsupported(unary, $"unary + on {operand.Type.Describe()}");
      default:
        throw this.Unsupported(unary, OperatorText(unary.Operator));
    }
  }

  /// <summary>
  /// <c>&amp;&amp;</c> and <c>||</c> as a value. Of two truth values it is the conjunction or the
  /// disjunction. Otherwise JavaScript yields one of the operands, chosen by whether the left one
  /// counts as true; the left operand is then computed twice, which is the same only without an effect.
  /// </summary>
  private IrExpr Logical(LogicalExpression logical) {
    if (logical.Operator == Operator.NullishCoalescing)
      return this.Coalesce(logical);

    if (this.EitherAbsent(logical) is { } absent)
      return absent;

    var or = logical.Operator == Operator.LogicalOr;
    var (left, right) = (types.Of(logical.Left), types.Of(logical.Right));
    if (left.Kind == JsKind.Boolean && right.Kind == JsKind.Boolean)
      return new IrBinary(or ? IrBinaryOp.LogicalOr : IrBinaryOp.LogicalAnd, this.Expression(logical.Left), this.Expression(logical.Right));

    // An object that is never absent counts as true: a || b is a, and b is never evaluated (#1409).
    if (!left.IsAbsent && types.Leftmost(logical) is not null)
      return this.Expression(logical.Left);

    if (types.Of(logical).Ir is not { IsStorable: true } type) {
      this.Expression(logical.Left);
      this.Expression(logical.Right);
      throw this.Unsupported(logical, $"{OperatorText(logical.Operator)} on {left.Describe()} and {right.Describe()}");
    }

    // A left operand with an effect is evaluated once, into a temporary that is tested and then yielded.
    if (Contains(logical.Left, node => node is CallExpression or NewExpression or UpdateExpression or AssignmentExpression)) {
      var evaluated = this.Evaluate(logical.Left);
      var (once, again) = this.Bound(evaluated.Expr);
      var test = this.Truth(evaluated with { Expr = once }, logical.Left);
      var kept = this.To(evaluated with { Expr = again }, type, logical.Left);
      var other = this.Value(logical.Right, type);
      return or ? new IrConditional(test, kept, other) : new IrConditional(test, other, kept);
    }

    var condition = this.Condition(logical.Left);
    var first = this.Value(logical.Left, type);
    var second = this.Value(logical.Right, type);
    return or ? new IrConditional(condition, first, second) : new IrConditional(condition, second, first);
  }

  /// <summary>Applies a binary operator the way <see cref="TypeInference.Decide"/> says it is computed; a compound assignment comes here as well.</summary>
  private Typed Binary(Operator op, Node left, Node right, Coercion coercion, Node whole) {
    // A step of a BigInt or a Number is the assignment of the member it holds, one further (#4394).
    if (this._unionSteps.TryGetValue(right, out var step))
      return this.Stepped(step, left);

    if (new[] { left, right }.FirstOrDefault(this.Diverges) is { } nothing)
      throw this.NoValue(nothing);

    if (this.AbsentTest(op, left, right) is { } absent)
      return new Typed(absent, JsType.Boolean);

    var operation = types.Decide(op, left, right, coercion);
    var operand = operation.Operand!;
    if (types.PartAt(left) is not null && this.Acts(right))
      this._followers[left] = right;

    IrExpr expression;
    switch (operation.Plan) {
      case Plan.Bitwise:
        // x | 0 is ToInt32(x): the coercion itself.
        expression = op == Operator.BitwiseOr && right is NumericLiteral { Value: 0 }
          ? this.Int32(left)
          : new IrBinary(Operation(op), this.Int32(left), this.Int32(right));
        break;
      case Plan.ShiftLogical:
        // x >>> 0 is ToUint32(x).
        expression = right is NumericLiteral { Value: 0 }
          ? this.Uint32(left)
          : new IrBinary(IrBinaryOp.ShiftRightLogical, this.Uint32(left), this.Int32(right));
        break;
      case Plan.WrapAdd:
        expression = new IrBinary(Operation(op), this.Word(left, coercion, operand), this.Word(right, coercion, operand));
        break;
      case Plan.IntegerDivide or Plan.BigDivide or Plan.BigShiftRight:
        var dividend = this.To(this.Evaluate(left), operand, left);
        var divisor = operation.Plan == Plan.BigShiftRight ? Count(right) : this.To(this.Evaluate(right), operand, right);
        // Under a coercion a quotient of integers is what JavaScript's quotient of doubles becomes (#1367).
        var quotient = operation.Plan == Plan.IntegerDivide && coercion is Coercion.Int32 or Coercion.Uint32 ? this.Quotient(op, dividend, divisor, left, right) : null;
        this.Divides |= operation.Plan != Plan.BigShiftRight && quotient is null;
        expression = Convert(quotient ?? new IrBinary(Operation(op), dividend, divisor), operation.Result.Ir!);
        break;
      case Plan.BigPower:
        expression = Convert(this.Power(this.To(this.Evaluate(left), IrType.BigInt, left), this.To(this.Evaluate(right), IrType.BigInt, right)), operation.Result.Ir!);
        break;
      case Plan.Float or Plan.CompareFloat:
        expression = new IrBinary(Operation(op), this.Float(left), this.Float(right));
        break;
      case Plan.Concat:
        expression = this.Concatenation(left, right);
        break;
      case Plan.CompareString:
        expression = this.StringComparison(op, left, right);
        break;
      case Plan.Power:
        var raised = this.Float(left);
        expression = new IrIntrinsic(IrIntrinsicOp.PowEcma, IrType.F64, [raised, this.Exponent(raised, this.Element(right, Coercion.None) ?? this.Evaluate(right), right)]);
        break;
      case Plan.Compare:
        expression = this.AbsentOperandEquality(op, left, right, operand) ?? new IrBinary(Operation(op), this.Compared(left, operand), this.Compared(right, operand));
        break;
      case Plan.Big:
        // A quotient and a remainder of arbitrary-precision integers trap on a zero divisor, where JavaScript throws a RangeError.
        this.Divides |= op is Operator.Division or Operator.Remainder;
        // An operand that may be absent beside one that is a present BigInt throws where it is absent (#2850).
        var shifts = op is Operator.LeftShift or Operator.RightShift;
        expression = new IrBinary(Operation(op), this.Big(left, coercion, operand, !types.Of(right).IsAbsent),
          shifts ? this.Count(right, !types.Of(left).IsAbsent) : this.Big(right, coercion, operand, !types.Of(left).IsAbsent));
        break;
      case Plan.Identity:
        expression = this.Identity(op, left, right, whole);
        break;
      case Plan.UnionIdentity:
        expression = this.UnionIdentity(op, left, right);
        break;
      case Plan.UnionTags:
        expression = this.UnionTags(op, left, right, operation.Result, whole);
        break;
      case Plan.Dynamic:
        expression = this.DynamicBinary(op, left, right);
        break;
      case Plan.Mixed:
        // Both operands are evaluated first, in order (ECMA-262 §13.15.3), then the TypeError is thrown.
        // A constant or a variable read does nothing, and is not written as a statement of its own.
        expression = new IrBlockValue(new IrBlock([.. new[] { this.Expression(left), this.Expression(right) }.Where(operand => operand is not (IrConst or IrBigConst or IrLocalRef))
          .Select(operand => new IrExprStmt(operand))]), this.Mixed(IrType.F64));
        // The value is never made: a Number to whatever reads it, and any number a place takes (To).
        return new Typed(expression, JsType.F64);
      default:
        // An operand that is refused for what it is comes first: it is the reason the operator has no type.
        this.Expression(left);
        this.Expression(right);
        if (op is Operator.Equality or Operator.Inequality or Operator.StrictEquality or Operator.StrictInequality
            && (types.Of(left).Kind == JsKind.Record || types.Of(right).Kind == JsKind.Record))
          throw this.Unsupported(whole, $"an object literal compared by identity ({OperatorText(op)})");

        throw this.Unsupported(whole, $"{OperatorText(op)} on {types.Of(left).Describe()} and {types.Of(right).Describe()}");
    }

    // An operator that reads its operands in another way than one by one would lose the TypeError.
    if (this._followers.Remove(left) | this._mismatches.Remove(right))
      throw this.Unsupported(whole, $"{OperatorText(op)} on {types.Whole(left).Describe()} and an operand with an effect");

    return new Typed(expression, operation.Result);
  }

  /// <summary>An operand of a comparison in the type both are compared in: an integer beside a BigInt is the BigInt of its value (#4387).</summary>
  private IrExpr Compared(Node operand, IrType type) {
    var value = this.Evaluate(operand);
    if (!type.IsBigInt || value.Type.Kind != JsKind.Number)
      return this.To(value, type, operand);

    return value.Type.IsWord ? Convert(value.Expr, type) : new IrConvert(type, this.Integral(value, operand), IrConversion.Trap);
  }

  /// <summary>The message of the TypeError of an operator on a BigInt and a Number, node's own.</summary>
  public const string MixedMessage = "Cannot mix BigInt and other types, use explicit conversions";

  private readonly Dictionary<IrType, string> _mixed = [];

  /// <summary>
  /// A call of the function of the module that throws the TypeError of a BigInt beside a Number (#2755) where a value of a type is
  /// expected: it never returns, and no target sees a statement behind a throw it would call unreachable.
  /// </summary>
  private IrCall Mixed(IrType type) {
    if (!this._mixed.TryGetValue(type, out var name)) {
      name = $"$mixed{this._mixed.Count}";
      this._mixed[type] = name;
      this.Callbacks.Add(new IrFunction(name, false, type, [], [], new IrBlock([
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1), [new IrStrConst(MixedMessage)]))])));
    }

    return new IrCall(name, type, []);
  }

  /// <summary>The operands an operator on a BigInt and a Number evaluates before it throws, or <see langword="null"/> for any other value.</summary>
  private IrBlock? Throws(IrExpr value)
    => value is IrBlockValue { Value: IrCall { Arguments: [] } call } block && this._mixed.ContainsValue(call.Function) ? block.Body : null;

  private static IrBinaryOp Operation(Operator op) => op switch {
    Operator.BitwiseOr => IrBinaryOp.Or,
    Operator.BitwiseXor => IrBinaryOp.Xor,
    Operator.BitwiseAnd => IrBinaryOp.And,
    Operator.LeftShift => IrBinaryOp.ShiftLeft,
    Operator.RightShift => IrBinaryOp.ShiftRight,
    Operator.Addition => IrBinaryOp.Add,
    Operator.Subtraction => IrBinaryOp.Subtract,
    Operator.Multiplication => IrBinaryOp.Multiply,
    Operator.Division => IrBinaryOp.Divide,
    Operator.Remainder => IrBinaryOp.Remainder,
    Operator.Equality or Operator.StrictEquality => IrBinaryOp.Equal,
    Operator.Inequality or Operator.StrictInequality => IrBinaryOp.NotEqual,
    Operator.LessThan => IrBinaryOp.Less,
    Operator.LessThanOrEqual => IrBinaryOp.LessOrEqual,
    Operator.GreaterThan => IrBinaryOp.Greater,
    _ => IrBinaryOp.GreaterOrEqual
  };

  /// <summary>The literal count of a <c>BigInt</c> shift, which the IR takes as an <c>i32</c>.</summary>
  /// <summary>
  /// The count of a <c>BigInt</c> shift as the <c>i32</c> the IR shifts by: a literal as it is, any
  /// other <c>BigInt</c> converted with the overflow trap, where JavaScript runs out of memory.
  /// </summary>
  private IrExpr Count(Node count, bool throwsAbsent = false) {
    if (count is BigIntLiteral literal && literal.Value >= int.MinValue && literal.Value <= int.MaxValue)
      return new IrConst(IrType.I32, (long)literal.Value);

    var value = this.Held(this.Evaluate(count), throwsAbsent);
    if (this.Throws(value.Expr) is { } never)
      return new IrBlockValue(never, this.Mixed(IrType.I32));

    if (value.Type is not { Kind: JsKind.BigInt, IsAbsent: false })
      throw this.Unsupported(count, $"{value.Type.Describe()} as a bigint");

    this.TrapsRange = true;
    return new IrConvert(IrType.I32, value.Expr, IrConversion.Trap);
  }

  private IrExpr Conditional(ConditionalExpression choice) {
    if (this.Diverges(choice.Consequent) || this.Diverges(choice.Alternate))
      throw this.NoValue(choice);

    // An operator that takes one member of a choice of a BigInt and a Number takes it of the whole value (#4394).
    if (types.Whole(choice).Ir is not { IsStorable: true } type) {
      this.Condition(choice.Test);
      this.Expression(choice.Consequent);
      this.Expression(choice.Alternate);
      throw this.Unsupported(choice, $"?: on {types.Of(choice.Consequent).Describe()} and {types.Of(choice.Alternate).Describe()}");
    }

    // A test of whether an array has a method is decided by its type: only the branch taken is lowered (#3019).
    if (this.ArrayMethodTest(choice.Test) is { } decided)
      return this.Checked(decided, this.Value(decided.Holds ? choice.Consequent : choice.Alternate, type));

    var condition = this.Condition(choice.Test);
    var (whenTrue, whenFalse) = this.Narrowed(choice.Test);
    // The branch that reads what the test proves present reads it present (#1409).
    var proven = types.PresentBranch(choice);
    IrExpr Branch(Node branch) {
      if (branch != proven)
        return this.Value(branch, type);

      var read = this.Evaluate(branch);
      return read.Expr.Type.IsOptional ? this.To(new Typed(new IrUnwrap(read.Expr) { IsTested = true }, read.Type.Present), type, branch) : this.To(read, type, branch);
    }

    var consequent = this.Within(whenTrue, choice.Consequent, () => Branch(choice.Consequent));
    var alternate = this.Within(whenFalse, choice.Alternate, () => Branch(choice.Alternate));
    return consequent.Type == alternate.Type ? new IrConditional(condition, consequent, alternate)
      : throw this.Unsupported(choice, "a conditional expression whose branches are objects of two classes");
  }

  private IrExpr Member(MemberExpression member) {
    if (member.Object is Identifier enumerated && this._model.Bindings.GetValueOrDefault(enumerated) is EnumObject named)
      return this.EnumMember(member, named);

    if (!member.Computed && types.Of(member.Object).Shape is { } shape)
      return this.FieldOf(member, shape);

    // An element of a typed array over a buffer of the function is the load of its bytes, and its length theirs by the width (#2926).
    if (this.ElementsOver(member.Object) is { } over)
      return member.Computed ? Read(LoadOver(over, this.Index(member.Property)))
        : member.Property is Identifier { Name: "length" } ? new IrBinary(IrBinaryOp.Divide, new IrArrayLength(over.Bytes), I32(over.Element.Size))
        : throw this.Unsupported(member, types.Text(member));

    if (member.Computed) {
      var array = this.Array(member.Object);
      var index = this.Index(member.Property);
      var load = new IrArrayLoad(array, index);
      if (this.Inside(member, load))
        return Read(load);

      // An element of variants outside the array is the undefined JavaScript reads there, which a variant holds (#4185).
      if (load.Type == IrType.Variant) {
        var (inside, element) = this.Guard(array, index);
        return new IrConditional(inside, element, _undefinedValue);
      }

      this._trappingReads.Add(load);
      return Read(load);
    }

    if (types.Names.Library(member) is { } library)
      return JavaScriptFloatApi.FindConstant(library) is { } constant ? Number(constant.Value) : throw this.Unsupported(member, library);

    if (member.Property is not Identifier { Name: "length" })
      throw this.Unsupported(member, types.Text(member));

    var measured = this.Array(member.Object);
    return measured.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [measured]) : new IrArrayLength(measured);
  }

  /// <summary>An element as JavaScript reads it: a binary32 number is the double it is.</summary>
  private static IrExpr Read(IrExpr element) => element.Type == IrType.F32 ? new IrConvert(IrType.F64, element) : element;

  /// <summary>
  /// An array to take an element or the length of. A constant table is read here and nowhere else:
  /// a table the file stores into or uses as a value is no constant, so its name is unknown there.
  /// </summary>
  private IrExpr Array(Node node) {
    if (node is Identifier identifier && this._model.Bindings.GetValueOrDefault(identifier) is ModuleConstant { Type.Kind: JsKind.Array } table) {
      this.Constants.Add(table);
      return new IrConstRef(table.Constant);
    }

    var array = this.Evaluate(node);
    return array.Type.Kind == JsKind.Array ? Spanned(array.Expr) : throw this.Unsupported(node, $"{types.Text(node)} as an array, which is {array.Type.Describe()}");
  }

  /// <summary>
  /// An index. JavaScript reads <c>undefined</c> at anything but the integer of an element; the
  /// imported code takes a double without its fraction and traps outside the array.
  /// </summary>
  private IrExpr Index(Node node) {
    var index = this.Present(this.Evaluate(node), node);
    if (index.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"{index.Type.Describe()} as an index");

    return index.Type.IsWord
      ? Convert(index.Expr, index.Type.Within(IrType.I32) ? IrType.I32 : IrType.U32)
      : new IrConvert(IrType.I32, this.Float(index, node), IrConversion.Trap);
  }

  /// <summary>
  /// The length of a new array: JavaScript drops the fraction and takes a NaN as 0, which is the
  /// saturating conversion; a negative length is refused by both.
  /// </summary>
  private IrExpr Length(Typed length, Node node) {
    length = this.Present(length, node);
    if (length.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"an array of the length {length.Type.Describe()}");

    return length.Type.IsWord
      ? Convert(length.Expr, length.Type.Within(IrType.I32) ? IrType.I32 : IrType.U32)
      : new IrConvert(IrType.I32, this.Float(length, node), IrConversion.Saturate);
  }

  private IrExpr Call(CallExpression call) {
    // An Array spread as the last argument of a call of a function of the file gives it its parameters from there (#2507).
    if (call.Arguments.Any(argument => argument is SpreadElement)
        && !(call.Arguments.Count(argument => argument is SpreadElement) == 1 && call.Arguments[^1] is SpreadElement && types.Names.Callee(call.Callee) is not null))
      throw this.Unsupported(call, "a spread argument");

    // An enum object handed to anything - Object.keys, a function - is used as a value, which it is not.
    if (call.Arguments.FirstOrDefault(argument => argument is Identifier && this._model.Bindings.GetValueOrDefault(argument) is EnumObject) is Identifier handed)
      return this.Name(handed);

    // Of a value that is an Array or a typed array, a method that tells them apart - map, sort, concat - is refused (#2344). slice does not
    // where they are one array type: it copies either into a new one of its kind, which the inference joins as well.
    if (call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: var method } } invoked && types.Of(invoked.Object) is { IsMixed: true } mixed
        && method is not ("indexOf" or "lastIndexOf" or "includes" or "join" or "at" or "forEach" or "every" or "some" or "reduce" or "find" or "findIndex" or "fill")
        && !(method == "slice" && mixed is { IsGrowable: false, IsView: false }))
      throw this.Unsupported(call, $"{method} of a value that is an Array or a typed array");

    var arguments = call.Arguments;
    var builtin = types.Names.Builtin(call);
    void Takes(int count) {
      if (arguments.Count != count)
        throw this.Unsupported(call, $"{builtin} with {arguments.Count} arguments");
    }

    IrExpr Constant(double value) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value));
    IrExpr Library(IrIntrinsicOp op, params IrExpr[] operands) => new IrIntrinsic(op, IrType.F64, operands);
    if (this.IntegerCall(call, builtin) is { } integer)
      return integer;

    switch (builtin) {
      case null when this.Concatenated(call) is { } joined:
        return joined;
      case null when this.ViewMethod(call) is { } view:
        return view;
      case null:
        return this.CallFunction(call);
      case "Array.isArray":
        Takes(1);
        return this.IsArray(arguments[0]);
      case "ArrayBuffer.isView":
        Takes(1);
        return this.IsArray(arguments[0], true);
      case "Object.freeze":
        return this.Expression(this.Frozen(call));
      case "Array.from":
        return this.ArrayFrom(call);
      case { } typedFrom when typedFrom.EndsWith(".from", System.StringComparison.Ordinal) && TypeInference.TypedArrays.TryGetValue(typedFrom[..^5], out var typedElement):
        return this.TypedArrayFrom(call, typedFrom, typedElement);
      case "Math.imul":
        Takes(2);
        return new IrBinary(IrBinaryOp.Multiply, this.Int32(arguments[0]), this.Int32(arguments[1]));
      case "Math.clz32":
        Takes(1);
        return new IrIntrinsic(IrIntrinsicOp.LeadingZeroCount, IrType.I32, [this.Uint32(arguments[0])]);
      // The host's random numbers and clocks (#2574): Math.random a draw of [0, 1), performance.now the monotonic clock in
      // milliseconds with their fraction, Date.now the wall clock in whole milliseconds since 1970 (ECMA-262 21.3.2.27, 21.4.3.1).
      case "Math.random":
        Takes(0);
        return IrHost.Of(IrHostOp.Random);
      case "crypto.getRandomValues":
        Takes(1);
        return this.RandomValues(call);
      case "performance.now":
        Takes(0);
        return new IrBinary(IrBinaryOp.Divide, new IrConvert(IrType.F64, IrHost.Of(IrHostOp.MonotonicClock)), Constant(1e6));
      case "Date.now":
        Takes(0);
        return new IrConvert(IrType.F64, new IrBinary(IrBinaryOp.Divide, IrHost.Of(IrHostOp.WallClock), new IrConst(IrType.I64, 1_000_000L)));
      case "Math.fround":
        Takes(1);
        return new IrConvert(IrType.F32, this.Float(arguments[0]));
      case "Math.trunc" or "Math.floor" or "Math.ceil" or "Math.round" or "Math.abs" or "Math.sqrt":
        Takes(1);
        return Library(builtin switch {
          "Math.trunc" => IrIntrinsicOp.Truncate,
          "Math.floor" => IrIntrinsicOp.Floor,
          "Math.ceil" => IrIntrinsicOp.Ceiling,
          "Math.round" => IrIntrinsicOp.RoundHalfUp,
          "Math.abs" => IrIntrinsicOp.Abs,
          _ => IrIntrinsicOp.Sqrt
        }, this.Float(arguments[0]));
      case "Math.sign":
        // Twice times 2^1023 takes every number but a zero and a NaN beyond 1, and leaves those two as
        // they are: clamped to -1…1 that is the sign, with the operand evaluated once.
        Takes(1);
        var huge = Constant(System.Math.ScaleB(1.0, 1023));
        var scaled = new IrBinary(IrBinaryOp.Multiply, new IrBinary(IrBinaryOp.Multiply, this.Float(arguments[0]), huge), huge);
        return Library(IrIntrinsicOp.Max, Library(IrIntrinsicOp.Min, scaled, Constant(1)), Constant(-1));
      case "Math.min" or "Math.max":
        var min = builtin == "Math.min";
        return arguments.Count == 0
          ? Constant(min ? double.PositiveInfinity : double.NegativeInfinity)
          : arguments.Select(argument => this.Float(argument)).Aggregate((first, second) => Library(min ? IrIntrinsicOp.Min : IrIntrinsicOp.Max, first, second));
      case "BigInt":
        Takes(1);
        var number = this.Evaluate(arguments[0]);
        if (number.Type.IsWord)
          return Convert(number.Expr, IrType.I64);

        if (number.Type is { Kind: JsKind.BigInt, IsAbsent: false })
          return number.Expr;

        // A literal text is the integer it spells, any other is parsed when it runs (#2489).
        if (number.Type is { Kind: JsKind.String, IsAbsent: false })
          return arguments[0] is StringLiteral { Value: var text }
            ? BigIntOf(text) is { } spelled ? BigNumber(spelled) : throw this.Unsupported(call, $"BigInt of '{text}', which is no integer")
            : this.BigIntOfText(number.Expr);

        if (number.Type is not { Kind: JsKind.Number, IsAbsent: false })
          throw this.Unsupported(call, $"BigInt of {number.Type.Describe()}");

        // A double is the integer it is; a fraction and a NaN are the RangeError JavaScript throws, an infinity traps.
        return new IrConvert(IrType.BigInt, this.Integral(number, arguments[0]), IrConversion.Trap);
      default:
        return JavaScriptFloatApi.Find(builtin) is { } member ? this.Library(call, member) : throw this.Unsupported(call, builtin);
    }
  }

  /// <summary>
  /// The array a call of <c>Object.freeze</c> hands over, which the translation takes as the value of
  /// the call: an Array, every later write to which throws or is refused (#3477), or an object of a class of the file that nothing writes
  /// once it is frozen (#2879), which is no deviation at all. A typed array, which JavaScript refuses to freeze unless it is empty,
  /// an object that may be written afterwards and anything else are refused.
  /// </summary>
  private Node Frozen(CallExpression call) {
    if (call.Arguments is not [not SpreadElement and var frozen])
      throw this.Unsupported(call, $"Object.freeze with {call.Arguments.Count} arguments");

    if (types.Of(frozen) is { Kind: JsKind.Object, IsAbsent: false, Class: { } type } && types.Freezable(type, frozen is ThisExpression ? call : null))
      return frozen;

    if (types.Of(frozen) is not { Kind: JsKind.Array, IsPlain: true })
      throw this.Unsupported(call, $"Object.freeze of {types.Of(frozen).Describe()}");

    return frozen;
  }

  /// <summary>
  /// <c>Array.from(a)</c> of an Array, a list or a typed array: a new Array of its elements, in the
  /// type of the elements (ECMA-262 §23.1.2.1, of an iterable and no mapping function). Of a list it is
  /// a copy of the list.
  /// </summary>
  private IrExpr ArrayFrom(CallExpression call, IrType? expected = null) {
    if (types.LengthFrom(call) is var (length, callback))
      return this.ArrayOfLength(call, length, callback, expected);

    if (call.Arguments is not [not SpreadElement and var source])
      throw this.Unsupported(call, $"Array.from with {call.Arguments.Count} arguments");

    if (types.Of(source) is not { Kind: JsKind.Array } from)
      throw this.Unsupported(call, $"Array.from of {types.Of(source).Describe()}");

    // The copy of a list in its own type is its slice; any other is the array [...a] makes, in the type of the place it goes to.
    var type = expected ?? types.Of(call).Ir!;
    if (from.IsGrowable && type == from.Ir) {
      var list = this.Expression(source);
      return new IrCall(this.ListSlice(list.Type), list.Type, [list, I32(0), I32(int.MaxValue)]);
    }

    var array = this.Spread([new SpreadElement(source) { Range = source.Range, Location = source.Location }], type.Element!, true);
    return type.IsList ? ListOp(IrCollectionOp.ListFromArray, type, array) : array;
  }

  /// <summary>
  /// <c>Array.from({ length: n }, f)</c> (#2392): a new array of <c>n</c> elements, <c>f(undefined, i)</c> the
  /// element at <c>i</c>, in the type of the place it goes to where every result fits it. A length that is no
  /// 32-bit integer, a callback that reads the <c>undefined</c> element or takes more, and a result that does
  /// not fit the place are refused.
  /// </summary>
  private IrExpr ArrayOfLength(CallExpression call, Node length, Node given, IrType? expected) {
    if (types.Of(length) is not { IsInteger: true } count || !count.Within(IrType.I32))
      throw this.Unsupported(length, $"Array.from of a length of {types.Of(length).Describe()}, not a 32-bit integer");

    if (types.Of(given).Kind != JsKind.Function)
      throw this.Unsupported(given, $"{types.Text(given)} as the callback of Array.from, which is no function of the file");

    var callback = this.Expression(given);
    var signature = callback.Type.Signature!;
    if (signature.Parameters.Count > 2)
      throw this.Unsupported(given, "a callback of Array.from with more than 2 parameters");

    if (types.ReadsElement(call))
      throw this.Unsupported(given, "a callback of Array.from that reads its first parameter, the undefined element");

    var result = expected ?? this.Storable(types.Of(call), call);
    var returned = types.Of(call).Element!;
    if (!ArrayCallbacks.Converts(signature.Result, result.Element!)
        || (signature.Result != result.Element && result.Element!.IsInteger && !(returned.IsExactInteger && returned.Within(result.Element))))
      throw this.Unsupported(given, $"a callback of Array.from that returns {JsType.Spell(signature.Result)} where {JsType.Spell(result.Element!)} is expected");

    var name = this.CallbackName("from");
    this.Callbacks.Add(ArrayCallbacks.BuildFrom(name, callback.Type, result));
    return new IrCall(name, result, [this.Value(length, IrType.I32), callback]);
  }

  /// <summary>
  /// A call of a function of the floating-point table: every argument as a double, as <c>ToNumber</c>
  /// makes it of a value of another kind (#1593). <c>Number.isNaN</c>, <c>isFinite</c>,
  /// <c>isInteger</c> and <c>isSafeInteger</c> convert nothing: of a value that is no number they are false.
  /// </summary>
  private IrExpr Library(CallExpression call, JavaScriptFloatMember member) {
    if (member.Arity is { } arity && call.Arguments.Count != arity)
      throw this.Unsupported(call, $"{member.Name} with {call.Arguments.Count} arguments");

    var arguments = new List<IrExpr>();
    foreach (var argument in call.Arguments) {
      var value = this.Evaluate(argument);
      if (member.Name.StartsWith("Number.is", System.StringComparison.Ordinal) && value.Type.Kind != JsKind.Number && value.Type.IsVariantable)
        return this.NumberTest(member, value, argument);

      arguments.Add(member.Name == "Math.pow" && arguments.Count == 1 ? this.Exponent(arguments[0], value, argument) : this.Float(value, argument));
    }

    return member.Lower(arguments) ?? throw this.Unsupported(call, $"{member.Name} of anything but a variable or a constant");
  }

  private IrExpr CallFunction(CallExpression call) {
    if (types.Names.Callee(call.Callee) is not { } callee)
      return this.Invocation(call);

    var target = types.ModelOf(callee);
    if (target.Problem is not null || target.Parameters.Exists(parameter => parameter.Entry is { Kind: JsKind.Conflict, IsDynamic: false, IsBigOrNumber: false } || parameter.Entry.Ir is { IsStorable: false }))
      throw this.Unsupported(call, $"a call of {callee.Name}, which cannot be imported");

    if (Extra(call.Arguments, target.Parameters.Count))
      throw this.Unsupported(call, $"a call of {callee.Name} with {call.Arguments.Count} arguments for {target.Parameters.Count} parameters");

    if (IsShaped(target))
      return this.ShapedCall(call, callee.Name, target);

    // Arguments past the parameters run behind the last one a parameter takes, or in front of the call where there is none (#4508).
    var surplus = this.Surplus(call.Arguments, target.Parameters.Count);

    var given = System.Math.Min(call.Arguments.Count, target.Parameters.Count);
    var arguments = new List<IrExpr>();
    if (call.Arguments is [.., SpreadElement spread]) {
      for (var index = 0; index < call.Arguments.Count - 1; ++index)
        arguments.Add(this.Argument(call, call.Arguments[index], target.Parameters[index]));

      arguments.AddRange(this.Spread(spread, target.Parameters.Skip(call.Arguments.Count - 1).ToList()));
      return new IrCall(callee.Name, target.ReturnType, arguments);
    }

    for (var index = 0; index < given; ++index)
      arguments.Add(this.Argument(call, call.Arguments[index], target.Parameters[index]));

    // A parameter no argument is given for is undefined.
    arguments.AddRange(this.Missing(call, target, given));

    return this.WithSurplus(arguments, surplus, new IrCall(callee.Name, target.ReturnType, arguments));
  }

  /// <summary>
  /// The parameters an Array or a list spread as the last argument gives (#2507): its elements from the first on, the Array
  /// evaluated once. An element past its length is the read past the length of an Array where it is passed, which traps (caveat
  /// <c>js-oob-read</c>); JavaScript passes undefined.
  /// </summary>
  private List<IrExpr> Spread(SpreadElement spread, List<Variable> parameters) {
    var value = this.Evaluate(spread.Argument);
    var type = value.Expr.Type;
    if (!type.IsArray && !type.IsList || value.Type.Element is not { } element)
      throw this.Unsupported(spread, $"a spread of {value.Type.Describe()}");

    if (parameters.Count == 0)
      throw this.Unsupported(spread, "a spread argument past the parameters");

    var (first, again) = this.Bound(value.Expr);
    var arguments = new List<IrExpr>();
    for (var index = 0; index < parameters.Count; ++index) {
      var source = index == 0 ? first : again;
      var at = new IrConst(IrType.I32, index);
      IrExpr read = type.IsList ? ListOp(IrCollectionOp.ListGet, type, source, at) : new IrArrayLoad(source, at);
      this.AccessesElements = true;
      var parameter = parameters[index];
      arguments.Add(this.To(new Typed(read, element), parameter.Parameter?.Type ?? this.Storable(parameter.Entry, spread), spread));
    }

    return arguments;
  }

  /// <summary>
  /// Whether arguments past the parameters of a function are none the translation evaluates and drops: a spread, whose length
  /// decides which parameters it gives, and one that awaits or yields.
  /// </summary>
  private static bool Extra(IReadOnlyList<Node> arguments, int parameters)
    => arguments.Skip(parameters).Any(argument => argument is SpreadElement || Contains(argument, part => part is AwaitExpression or YieldExpression));

  /// <summary>
  /// The statements that evaluate the arguments past the parameters of a function, in order, as JavaScript evaluates every argument
  /// (ECMA-262 §13.3.8.1, #4508): one that calls, constructs, assigns or steps, and one that may throw, a read of a property of what may be
  /// null or undefined or a quotient of BigInts. Any other does nothing and is dropped (#2495): <c>super(algorithm, isInverse)</c> of a base
  /// class that takes the algorithm alone.
  /// </summary>
  private List<IrStmt> Surplus(IReadOnlyList<Node> arguments, int parameters)
    => [.. arguments.Skip(parameters).Where(argument => this.MayThrow(argument) || Contains(argument, part
      => part is CallExpression or NewExpression or UpdateExpression or AssignmentExpression or TaggedTemplateExpression
        || part is BinaryExpression { Operator: Operator.Division or Operator.Remainder or Operator.Exponentiation } quotient && types.Of(quotient.Right).Kind is JsKind.BigInt or JsKind.Conflict))
      .SelectMany(argument => this.Evaluated(this.Expression(argument)))];

  /// <summary>
  /// A call whose surplus arguments run where JavaScript runs them: behind the last argument given, which keeps the value it has before them,
  /// or in front of the call where no parameter takes one.
  /// </summary>
  private IrExpr WithSurplus(List<IrExpr> arguments, List<IrStmt> surplus, IrExpr call) {
    if (surplus.Count == 0)
      return call;

    if (arguments.Count == 0)
      return new IrBlockValue(new IrBlock(surplus), call);

    arguments[^1] = this.Before(arguments[^1], surplus);
    return call;
  }

  /// <summary>The value of an expression evaluated before some statements, which run before the value is used.</summary>
  private IrExpr Before(IrExpr value, List<IrStmt> then) {
    if (then.Count == 0)
      return value;

    var steps = new List<IrStmt>();
    var kept = value is IrConst ? value : this.Kept(value, steps);
    return new IrBlockValue(new IrBlock([.. steps, .. then]), kept);
  }

  /// <summary>What a value gives once the statements in front of it ran, as an assignment gives the variable it stored into.</summary>
  private static IrExpr Given(IrExpr value) => value is IrBlockValue block ? Given(block.Value) : value;

  /// <summary>An answer the type of a value gives alone, behind the statements the value runs: an assignment (#4918).</summary>
  private IrExpr Behind(IrExpr value, IrExpr answer)
    => value is IrBlockValue block ? new IrBlockValue(new IrBlock([.. this.Discarded(block)]), answer) : answer;

  private string? _emptyStrings;

  /// <summary>A length as an <c>int32</c>; one past it traps.</summary>
  private static IrExpr Int32Length(IrExpr length) => length.Type == IrType.I32 ? length : new IrConvert(IrType.I32, length, IrConversion.Trap);

  /// <summary>The function of the module that makes an array of empty strings of a length, by a list, since the IR makes no array of strings without its elements.</summary>
  private string EmptyStrings() {
    if (this._emptyStrings is { } known)
      return known;

    var name = this._emptyStrings = "$emptyStrings";
    var list = IrType.List(IrType.String);
    var (length, made, at) = (new IrLocal("n", IrType.I32), new IrLocal("l", list), new IrLocal("i", IrType.I32));
    this.Callbacks.Add(new IrFunction(name, false, IrType.Array(IrType.String), [length], [made, at], new IrBlock([
      new IrDeclare(made, ListOp(IrCollectionOp.ListNew, list)),
      new IrDeclare(at, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrLocalRef(length)), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(made), new IrStrConst(""))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
      ])),
      new IrReturn(ListOp(IrCollectionOp.ListCopyToArray, list, new IrLocalRef(made)))
    ])));
    return name;
  }

  private string? _undefinedElements;

  /// <summary>The function of the module that makes an array of variants of a length, each the <c>undefined</c> JavaScript reads of a hole; a new variant of the IR is empty, which no value of JavaScript is (#4185).</summary>
  private string UndefinedElements() {
    if (this._undefinedElements is { } known)
      return known;

    var name = this._undefinedElements = "$undefinedElements";
    var type = IrType.Array(IrType.Variant);
    var (length, made, at) = (new IrLocal("n", IrType.I32), new IrLocal("a", type), new IrLocal("i", IrType.I32));
    this.Callbacks.Add(new IrFunction(name, false, type, [length], [made, at], new IrBlock([
      new IrDeclare(made, new IrNewArray(type, new IrLocalRef(length))),
      new IrDeclare(at, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrLocalRef(length)), new IrBlock([
        new IrStore(new IrLocalRef(made), new IrLocalRef(at), _undefinedValue),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
      ])),
      new IrReturn(new IrLocalRef(made))
    ])));
    return name;
  }

  /// <summary>A new typed array of a length or of listed elements, or a new <c>Array</c> of a length.</summary>
  private IrExpr New(NewExpression creation, IrType type) {
    var name = creation.Callee is Identifier constructor && !this._model.Bindings.ContainsKey(constructor) ? constructor.Name : null;
    var arguments = creation.Arguments;
    if (name == "Array") {
      if (arguments.Count > 1 || arguments.FirstOrDefault() is SpreadElement)
        throw this.Unsupported(creation, "new Array with anything but one length");

      // No string of the IR is undefined: an element of strings never stored reads the empty string, as join writes it (#2490).
      if (type.Element!.IsString)
        return new IrCall(this.EmptyStrings(), type, [arguments.Count == 0 ? I32(0) : Int32Length(this.ArrayLength(arguments[0]))]);

      if (arguments.Count == 0)
        return new IrNewArray(type, new IrConst(IrType.I32, 0));

      if (type.Element == IrType.Variant)
        return new IrCall(this.UndefinedElements(), type, [Int32Length(this.ArrayLength(arguments[0]))]);

      return new IrNewArray(type, this.ArrayLength(arguments[0]));
    }

    // The buffer of a const that nothing but new DataView reads is the bytes the views read and write (#2530).
    if (name == "ArrayBuffer" && this._viewedBuffers.Contains(creation) && arguments is [not SpreadElement])
      return new IrNewArray(IrType.Array(IrType.U8), this.Length(this.Evaluate(arguments[0]), arguments[0]));

    // A Uint8Array over a buffer of the function is its bytes; any other typed array over one is read only for its elements (#2926).
    if (this.BufferView(creation) is { } over)
      return over.Element == IrType.U8 ? over.Bytes : throw this.Unsupported(creation, $"new {name} over an ArrayBuffer used other than for its elements and its length");

    if (name is null || !TypeInference.TypedArrays.TryGetValue(name, out var element))
      throw this.Unsupported(creation, $"new {types.Text(creation.Callee)}");

    if (arguments is [ArrayExpression elements])
      return this.TypedOf(elements, type, element);

    if (arguments.Count != 1 || arguments[0] is SpreadElement)
      throw this.Unsupported(creation, $"new {name} with anything but one length or a list of elements");

    var given = this.Evaluate(arguments[0]);
    return given.Type.Kind == JsKind.Array
      ? this.TypedFrom(given, type, element, arguments[0])
      : new IrNewArray(type, this.Length(given, arguments[0]));
  }

  /// <summary>
  /// <c>Uint8Array.from(a)</c> of an Array, a list or a typed array (#2515; ECMA-262 §23.2.2.1 %TypedArray%.from, of an iterable and
  /// no mapping function): the new typed array <c>new Uint8Array(a)</c> makes of it. Of <c>null</c>, which the constructor takes as
  /// the length 0, <c>from</c> throws a TypeError: the copy reads the length of the null and traps. A mapping function is refused.
  /// </summary>
  private IrExpr TypedArrayFrom(CallExpression call, string name, IrType element) {
    if (call.Arguments is not [not SpreadElement and var source])
      throw this.Unsupported(call, $"{name} with {call.Arguments.Count} arguments");

    if (source is ArrayExpression elements)
      return this.TypedOf(elements, types.Of(call).Ir!, element);

    var given = this.Evaluate(source);
    if (given.Type.Kind != JsKind.Array)
      throw this.Unsupported(call, $"{name} of {given.Type.Describe()}");

    return this.TypedFrom(given, types.Of(call).Ir!, element, source, false);
  }

  /// <summary>
  /// The typed array of the elements an Array literal lists, each converted as a store into it converts it. A spread element adds
  /// the elements of an Array, a list or a typed array, each converted alike (#2756): <c>new Uint8Array([...a, ...b])</c> iterates
  /// each part in order (ECMA-262 §13.2.4.1 ArrayAccumulation, then §23.2.5.1.2 InitializeTypedArrayFromList). A spread of
  /// <c>null</c> traps where JavaScript throws a TypeError; a spread of anything but an array is refused by name.
  /// </summary>
  private IrExpr TypedOf(ArrayExpression elements, IrType type, IrType element) {
    var coercion = element.IsInteger && !element.IsLong ? Coercion.Int32 : Coercion.None;
    IrExpr Item(Node item) => this.Stored(this.Evaluate(item, coercion), element, false, item);
    if (!elements.Elements.Any(item => item is SpreadElement))
      return new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, this.Elements(elements).Select(Item).ToList());

    if (elements.Elements.Any(item => item is null))
      throw this.Unsupported(elements, "an array literal with a hole");

    var parts = new List<IrExpr>();
    var run = new List<IrExpr>();
    foreach (var item in elements.Elements) {
      if (item is not SpreadElement spread) {
        run.Add(Item(item!));
        continue;
      }

      if (run.Count > 0)
        parts.Add(new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, run));

      run = [];
      var held = this.Evaluate(spread.Argument);
      if (held.Type.Kind != JsKind.Array)
        throw this.Unsupported(spread, $"a spread of {held.Type.Describe()}");

      parts.Add(this.TypedFrom(held, type, element, spread, false));
    }

    if (run.Count > 0)
      parts.Add(new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, run));

    return parts.Aggregate((joined, next) => new IrCall(this.Concat(type), type, [joined, next]));
  }

  /// <summary>
  /// <c>new Uint8Array(a)</c> of an Array, a list or a typed array (#2479; ECMA-262 §23.2.5.1.2, InitializeTypedArrayFromArrayLike
  /// and InitializeTypedArrayFromTypedArray): a new typed array of as many elements, each converted as a store into it converts
  /// it - ToUint8 of a number wraps, a fraction is cut. <c>null</c> and <c>undefined</c>, which are no objects, are the length 0
  /// (ToIndex of both is 0), and so is an empty array; an array that may be either is the null reference of the IR (#2756).
  /// </summary>
  private IrExpr TypedFrom(Typed source, IrType type, IrType element, Node node, bool nullIsEmpty = true) {
    if (source.Type.Element is not { } items || source.Expr.Type is not { } given || !(given.IsArray || given.IsList))
      throw this.Unsupported(node, $"new {JsType.Spell(element)} array of {source.Type.Describe()}");

    IrExpr Converted(IrExpr item) => this.Stored(new Typed(item, items), element, false, node);
    IrExpr Copied(IrExpr array) => this.Copy(array.Type.IsList ? ListOp(IrCollectionOp.ListCopyToArray, array.Type, array) : array, type, Converted);
    if (!(source.Type.MayBeNull || source.Type.MayBeUndefined) || !nullIsEmpty)
      return Copied(source.Expr);

    var into = new List<IrStmt>();
    var once = this.Once(source.Expr, into);
    var made = new IrConditional(new IrIsNull(once), new IrNewArray(type, I32(0)), Copied(once));
    return into.Count == 0 ? made : new IrBlockValue(new IrBlock(into), made);
  }

  /// <summary>
  /// The length of <c>new Array(n)</c>. new Array(1.5) throws a RangeError where new Uint8Array(1.5) has one
  /// element: a length that is no proven integer is checked, as ECMA-262 §23.1.1.1 does - a fraction or a NaN
  /// raises a RangeError, a number outside 0 to 2^32 - 1 its 'integer overflow'.
  /// </summary>
  private IrExpr ArrayLength(Node node) {
    var count = this.Present(this.Evaluate(node), node);
    if (count.Type.IsWord)
      return this.Length(count, node);

    if (count.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"new Array of a length that is no number, which is {count.Type.Describe()}");

    return new IrConvert(IrType.U32, count.Type.IsExactInteger ? this.Float(count, node) : this.Integral(count, node), IrConversion.Trap);
  }

  /// <summary>An array literal as an array of the given element type.</summary>
  private IrExpr ArrayLiteral(ArrayExpression literal, IrType element) {
    if (literal.Elements.Any(item => item is null))
      throw this.Unsupported(literal, "an array literal with a hole");

    // [x, ...a]: the parts joined, each spread copied (#1405).
    if (literal.Elements.Any(item => item is SpreadElement))
      return this.Spread(literal, element);

    return new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(element), this.Elements(literal).Select(item => this.Value(item, element)).ToList());
  }

  /// <summary>The elements of a literal that has neither a hole nor a spread element, which a typed array and a <c>Map</c> or a <c>Set</c> are made of.</summary>
  private List<Node> Elements(ArrayExpression literal)
    => literal.Elements.Select(item => item switch {
      null => throw this.Unsupported(literal, "an array literal with a hole"),
      SpreadElement spread => throw this.Unsupported(spread, "a spread element in the elements of a Map or a Set"),
      _ => (Node)item
    }).ToList();

  /// <summary>
  /// A condition. A truth value is one; a number counts as true unless it is a zero or a NaN, a
  /// <c>BigInt</c> unless it is zero. <c>&amp;&amp;</c> and <c>||</c> combine what their operands count as.
  /// </summary>
  private IrExpr Condition(Node node) {
    if (node is LogicalExpression loose && this.EitherAbsent(loose) is { } absent)
      return absent;

    // Before the operands are lowered: one that whether an array has a method rules out is not (#3019).
    if (this.ArrayMethodTruth(node) is { } feature)
      return feature;

    if (node is LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } logical) {
      var or = logical.Operator == Operator.LogicalOr;
      var (whenTrue, whenFalse) = this.Narrowed(logical.Left);
      var first = this.Condition(logical.Left);
      return new IrBinary(or ? IrBinaryOp.LogicalOr : IrBinaryOp.LogicalAnd, first, this.Within(or ? whenFalse : whenTrue, logical.Right, () => this.Condition(logical.Right)));
    }

    return this.BelowTruth(node) ?? this.ElementTruth(node) ?? this.MethodTruth(node) ?? this.Truth(this.Evaluate(node), node);
  }

  /// <summary>
  /// <c>x === null || x === undefined</c>, and <c>x !== null &amp;&amp; x !== undefined</c>, of one name, in either
  /// order and with the literals on either side: the loose <c>x == null</c> and <c>x != null</c>, which take both absent values alike, so
  /// that a place both reach need not tell them apart (#2876); <see langword="null"/> for any other expression.
  /// </summary>
  private IrExpr? EitherAbsent(LogicalExpression logical) {
    var strict = logical.Operator switch {
      Operator.LogicalOr => Operator.StrictEquality,
      Operator.LogicalAnd => Operator.StrictInequality,
      _ => (Operator?)null
    };
    if (strict is null || logical.Left is not BinaryExpression first || logical.Right is not BinaryExpression second
        || first.Operator != strict || second.Operator != strict || this.Absent(first) is not var (one, oneLiteral) || this.Absent(second) is not var (other, otherLiteral)
        || (oneLiteral is NullLiteral) == (otherLiteral is NullLiteral) || !SameReference(one, other))
      return null;

    return this.AbsentTest(strict == Operator.StrictEquality ? Operator.Equality : Operator.Inequality, one, oneLiteral);
  }

  /// <summary>The operand and the absent literal of a comparison with <c>null</c> or <c>undefined</c>, or <see langword="null"/>.</summary>
  private (Node Operand, Node Literal)? Absent(BinaryExpression comparison)
    => types.Names.IsAbsentLiteral(comparison.Right) && !types.Names.IsAbsentLiteral(comparison.Left) ? (comparison.Left, comparison.Right)
      : types.Names.IsAbsentLiteral(comparison.Left) && !types.Names.IsAbsentLiteral(comparison.Right) ? (comparison.Right, comparison.Left)
      : null;

  /// <summary>
  /// Whether two operands are one name, which reading twice does not change. A member is not: a getter runs on each read, and the
  /// loose test reads it once.
  /// </summary>
  private static bool SameReference(Node first, Node second) => first is Identifier a && second is Identifier b && a.Name == b.Name;

  /// <summary>Whether a value that is evaluated already counts as true, by the rules of <see cref="Condition"/>.</summary>
  private IrExpr Truth(Typed evaluated, Node node) {
    // An absent BigInt is false, whichever absent value it is, and a present one is true unless it is 0n (#2850).
    if (evaluated is { Type: { Kind: JsKind.BigInt, MayBeUndefined: true }, Expr.Type: { IsOptional: true, Underlying.IsBigInt: true } }
        && !(evaluated.Expr is IrLocalRef { Local: var tested } && this._present.Contains(tested))) {
      var (held, read) = this.Bound(evaluated.Expr);
      return new IrBinary(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, new IrIsNone(held)),
        new IrBinary(IrBinaryOp.NotEqual, new IrUnwrap(read) { IsTested = true }, new IrBigConst(0)));
    }

    var value = this.Present(evaluated, node);
    switch (value.Type.Kind) {
      case JsKind.Boolean:
        return value.Expr;
      // A BigInt or a Number counts as true as the member it holds does (#3015).
      case JsKind.Conflict when value.Expr.Type.IsUnion:
        return this.Split(value, member => this.Truth(member, node));
      case JsKind.Conflict:
        return this.Helper(JsHelpers.Truthy, IrType.Bool, value.Expr);
      case JsKind.Number when value.Type.IsInteger:
        var word = Convert(value.Expr, value.Type.Within(IrType.I32) ? IrType.I32 : IrType.U32);
        return new IrBinary(IrBinaryOp.NotEqual, word, new IrConst(word.Type, 0));
      case JsKind.Number:
        // |x| > 0 is false for both zeros and for a NaN, and evaluates x once.
        var magnitude = new IrIntrinsic(IrIntrinsicOp.Abs, IrType.F64, [this.Float(value, node)]);
        return new IrBinary(IrBinaryOp.Greater, magnitude, new IrConst(IrType.F64, 0));
      case JsKind.BigInt when value.Type.Ir is { } wide:
        return new IrBinary(IrBinaryOp.NotEqual, Convert(value.Expr, wide), wide.IsBigInt ? new IrBigConst(0) : new IrConst(wide, 0));
      // A string counts as true unless it is empty or, where an absent value reaches it, null (#1370).
      case JsKind.String when !value.Type.IsAbsent:
        return new IrBinary(IrBinaryOp.NotEqual, Str(IrIntrinsicOp.StrLength, IrType.I32, value.Expr), I32(0));
      case JsKind.String:
        var (text, again) = this.Bound(value.Expr);
        return new IrBinary(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(text)), new IrBinary(IrBinaryOp.NotEqual, Str(IrIntrinsicOp.StrLength, IrType.I32, again), I32(0)));
      // An object, an array or a function counts as true unless it is null (#1365); a list only where an absent value reaches it (#1403).
      case JsKind.Object or JsKind.Array or JsKind.Function when value.Expr.Type.IsNullable && !(value.Expr.Type.IsList && !value.Type.IsAbsent):
        return new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(value.Expr));
      // A list nothing absent reaches, a map or a set is never null in the IR: present, it counts as true; read without an effect, it is nothing but that.
      // An assignment that gives it happens all the same (#4918).
      case JsKind.Array or JsKind.Map or JsKind.Set when value.Expr.Type.IsCollection && !IrTree.Nodes(Given(value.Expr)).Any(part => part is IrCall or IrStep or IrMethodCall or IrNew or IrCollection):
        return this.Behind(value.Expr, new IrConst(IrType.Bool, 1));
      default:
        throw this.Unsupported(node, $"{value.Type.Describe()} as a condition");
    }
  }

  /// <summary>
  /// <c>Array.isArray</c> of a value whose type says what it is (#1365): an <c>Array</c> - a list - is
  /// one where it is not null, a typed array, a string, a number or an object never is. The value is
  /// read only where it may be null, and it may have no effect where it is not read. <c>ArrayBuffer.isView</c>
  /// is the same of a typed array or a view (#2373).
  /// </summary>
  private IrExpr IsArray(Node node, bool view = false) {
    var name = view ? "ArrayBuffer.isView" : "Array.isArray";
    var value = this.Evaluate(node);
    // A field of both that carries the kind of its value says which it holds (#2792); a constructor sets it only once the object is made.
    if (!view && value.Type.IsMixed && node is MemberExpression { Object: Identifier or ThisExpression } held && KindTags.FieldOf(types, held) is { Kind: { } kind }) {
      if (held.Object is ThisExpression && this._model.Candidate.Member == MemberKind.Constructor)
        throw this.Unsupported(node, $"{name} of a field of an Array or a typed array in a constructor");

      return new IrFieldLoad(this.Expression(held.Object), kind);
    }

    // A typed array is no Array, but JSDoc's uint8[] that nothing decided may have meant one (#1374); a place both reach may hold either (#2344).
    if (value.Type.IsMixed)
      throw this.Unsupported(node, value.Type.IsStated ? $"{name} of {value.Type.Describe()}, which JSDoc may have meant as an Array" : $"{name} of a value that is an Array or a typed array");

    // Of a typed array or a view ArrayBuffer.isView is what Array.isArray is of an Array (#2373).
    var tested = value.Type is { Kind: JsKind.Array } array && array.IsPlain != view;
    // One whose type has no absent value is an Array where it is read, an array of fixed length as well as a list (#2650);
    // an array of fixed length that an effect makes is read for the effect, and tested for null.
    // What an assignment stores is evaluated with it and only what it gives counts here (#4918).
    var effect = IrTree.Nodes(Given(value.Expr)).Any(part => part is IrCall or IrStep or IrMethodCall or IrNew or IrCollection);
    if (tested && value.Expr.Type.IsNullable && (value.Type.IsAbsent || effect && !value.Expr.Type.IsList))
      return new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(value.Expr));

    if (TestsClass(value.Expr))
      throw this.Unsupported(node, $"{name} of {types.Text(node)}, which only some of the classes below declare");

    if (effect)
      throw this.Unsupported(node, $"{name} of an operand with an effect");

    // A field of a class of a required file that no array reaches holds null alone, which no Array is (#2379).
    if (value.Type is { Kind: JsKind.Array, IsPlain: false, IsStated: true } && node is MemberExpression { Computed: false } read
        && types.Of(read.Object).Class is { IsHelper: true } && value.Expr.Type.IsNullable)
      return new IrUnary(IrUnaryOp.LogicalNot, new IrIsNull(value.Expr));

    // A typed array is no Array, but JSDoc's uint8[] that nothing decided may have meant one (#1374).
    if (value.Type is { Kind: JsKind.Array, IsPlain: false, IsStated: true })
      throw this.Unsupported(node, $"{name} of {value.Type.Describe()}, which JSDoc may have meant as an Array");

    return this.Behind(value.Expr, new IrConst(IrType.Bool, tested ? 1 : 0));
  }

  /// <summary>A number as a double: an integer of up to 32 bits and a binary32 number are doubles exactly.</summary>
  private IrExpr Float(Typed value, Node node) {
    // A variant, a truth value and a string are numbers as ToNumber makes them (#1593).
    if (value.Type.Kind != JsKind.Number && value.Type.IsVariantable)
      return this.Unboxed(this.Boxed(value, node), IrType.F64, node);

    value = this.Present(value, node);
    if (value.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"{value.Type.Describe()} as a number");

    return Convert(value.Expr, IrType.F64);
  }

  private IrExpr Float(Node node) => this.Float(this.Element(node, Coercion.None) ?? this.Evaluate(node), node);

  /// <summary>
  /// The exponent of a power of the constant 2: a whole double that is never NaN and that the int32 holds is computed as a double, as
  /// before, and only its result is that integer made a float again, so that the legalization makes the power <c>ScaleB(1, n)</c> rather
  /// than the exponential (#3401). <c>bitPos % 8</c> stays the remainder of the double, rounded as it is past 2^53; its -0 is the 0 that
  /// gives the same power. Any other exponent, and the exponent of any other base, is the double; so is one that <see cref="Magnitude"/>
  /// does not prove finite: its type is that of the integers alone, where a remainder of an infinity or an element past the end is a NaN.
  /// </summary>
  private IrExpr Exponent(IrExpr raised, Typed value, Node node) {
    var exponent = this.Float(value, node);
    return raised is IrConst { Type: var type } two && type == IrType.F64 && two.Value == IrOperators.Bits(IrType.F64, 2.0)
      && value.Type is { IsWhole: true, IsAbsent: false, MayBeNaN: false } whole && whole.Within(IrType.I32) && this.Magnitude(exponent) is not null
        ? Convert(new IrConvert(IrType.I32, exponent, IrConversion.Saturate), IrType.F64)
        : exponent;
  }

  /// <summary>The bits below which the constants of a function that hold a finite double stay, by the very local: one of another function may have its name (<see cref="Magnitude"/>).</summary>
  private readonly Dictionary<IrLocal, int> _magnitudes = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The number of bits below whose power of 2 a double stays, whatever the program does, or <see langword="null"/> where it may be an
  /// infinity or a NaN (#3401): integers made doubles and finite constants, their sums, differences and products as long as they stay
  /// below 2^1023, remainders by a constant that is not 0, and constants of the function that hold one of these.
  /// </summary>
  private int? Magnitude(IrExpr value) {
    var bits = value switch {
      IrConst { Type.Kind: IrTypeKind.F64 } constant => Finite(constant),
      IrConvert { Operand.Type: { IsInteger: true, Bits: var width } } => width,
      IrLocalRef { Local: var local } => this._magnitudes.TryGetValue(local, out var held) ? held : null,
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: var left, Right: var right } => this.Magnitude(left) is { } a && this.Magnitude(right) is { } b ? int.Max(a, b) + 1 : null,
      IrBinary { Op: IrBinaryOp.Multiply, Left: var left, Right: var right } => this.Magnitude(left) + this.Magnitude(right),
      IrBinary { Op: IrBinaryOp.Remainder, Left: var left, Right: IrConst divisor } => this.Magnitude(left) is not null && Finite(divisor) is > 0 and var below ? below : null,
      _ => (int?)null
    };
    return bits < 1023 ? bits : null;

    // An integer divisor other than 0 has a bit at least; a fraction below 1 has none and proves nothing here.
    static int? Finite(IrConst constant)
      => BitConverter.Int64BitsToDouble(constant.Value) is var number && !double.IsFinite(number) ? null : number == 0 ? 0 : int.Max(0, Math.ILogB(number) + 1);
  }

  /// <summary>A Number where an integer is required, as a double: itself where it has no fraction, else a <c>RangeError</c>.</summary>
  private IrExpr Integral(Typed value, Node node) => this.Helper(JsHelpers.Integer, IrType.F64, this.Float(value, node));

  /// <summary><c>ToInt32</c> of a number: of a proven integer its value modulo 2^32, of a double the operation ECMA-262 defines.</summary>
  private IrExpr Int32(Typed value, Node node) {
    value = this.Present(value, node);
    return value.Type.IsInteger ? Convert(value.Expr, IrType.I32) : new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [this.Float(value, node)]);
  }

  private IrExpr Int32(Node node) => this.Int32(this.Element(node, Coercion.Int32) ?? this.Evaluate(node, Coercion.Int32), node);

  /// <summary><c>ToUint32</c> of a number.</summary>
  private IrExpr Uint32(Node node) {
    var value = this.Present(this.Element(node, Coercion.Uint32) ?? this.Evaluate(node, Coercion.Uint32), node);
    return value.Type.IsInteger ? Convert(value.Expr, IrType.U32) : new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [this.Float(value, node)]);
  }

  /// <summary>An operand of a wrapped sum: a 32-bit integer of which only the value modulo 2^32 matters.</summary>
  private IrExpr Word(Node node, Coercion coercion, IrType type) => Convert(this.Present(this.Evaluate(node, TypeInference.Modulo(coercion)), node).Expr, type);

  /// <summary>An operand of a 64-bit operation under a wrapper: a <c>BigInt</c> of which only the value modulo 2^64 matters.</summary>
  private IrExpr Big(Node node, Coercion coercion, IrType type, bool throwsAbsent = false) {
    var value = this.Held(this.Evaluate(node, coercion), throwsAbsent);
    // An operand that always throws has no value to take (#4387).
    if (this.Throws(value.Expr) is { } never)
      return new IrBlockValue(never, this.Mixed(type));

    return value.Type is { Kind: JsKind.BigInt, IsAbsent: false } ? Convert(value.Expr, type) : throw this.Unsupported(node, $"{value.Type.Describe()} as a bigint");
  }

  /// <summary>
  /// The BigInt an operand that may be absent holds (#2850): the variable a test proved present, or, beside a BigInt that is
  /// present, the value unwrapped where it is read. <c>null op 1n</c> throws a TypeError, as ToNumeric makes the Number 0 of null, and
  /// the unwrap traps there and nowhere else. Anywhere else - <c>null * null</c> is the Number 0, <c>~null</c> is -1 - the value stays
  /// as it is, which the caller refuses.
  /// </summary>
  private Typed Held(Typed value, bool throwsAbsent)
    => value is not { Type.Kind: JsKind.BigInt, Expr.Type.IsOptional: true } ? value
      : value.Expr is IrLocalRef { Local: var local } && this._present.Contains(local) ? new Typed(new IrUnwrap(value.Expr) { IsTested = true }, value.Type.Present)
      : throwsAbsent && value.Type.IsAbsent ? new Typed(new IrUnwrap(value.Expr), value.Type.Present)
      : value;

  /// <summary>
  /// An expression where a type is fixed: a result, an argument, the value of a variable. An array
  /// literal and a new <c>Array</c> take the element type of the place they go to, which is the type
  /// the inference found for everything stored into the array.
  /// </summary>
  /// <summary>
  /// The value of an argument as the parameter takes it: of its type, and for a parameter the function
  /// reads only under <c>ToInt32</c> or <c>ToUint32</c> any integer of up to 32 bits wrapped into it,
  /// which leaves the low 32 bits those coercions see as they are.
  /// </summary>
  private IrExpr Argument(Node call, Node argument, Variable parameter, IrType? stated = null) {
    var type = stated ?? parameter.Parameter?.Type ?? this.Storable(parameter.Entry, argument);
    // A view passed for an array of the same elements that the function only reads is a copy of the view: nobody writes the copy,
    // so nobody sees it is one (#2839). Not where something the call runs may write the array the view is of, nor where the function
    // keeps the parameter past the call, after which a write to the array would not be seen through the copy (#2675).
    if (type is { IsArray: true, Element: { } stored } && types.Of(argument) is { IsView: true } && types.OnlyReads(parameter)
        && !types.TellsCopy(this._model, call, argument, parameter)
        && Spanned(this.Expression(argument)) is { Type.IsView: true, Type.Element: var viewed } view && viewed == stored)
      return new IrIntrinsic(IrIntrinsicOp.ViewToArray, type, [view]);

    // So is each view of an array literal passed for arrays of those elements that the function only reads, and their arrays (#2839).
    // Rows that are lists, where a plain Array reaches them as well, take each typed array and view as the list of its elements (#3131);
    // a literal with a row that may be null is copied below, which keeps the null (#3827).
    if (type is { IsArray: true } or { IsList: true } && type.Element is { IsArray: true } or { IsList: true } && type.Element.Element is { } parts && argument is ArrayExpression ofViews
        && ofViews.Elements.All(item => item is not null and not SpreadElement) && types.OnlyReadsElements(parameter)
        && (type.Element.IsArray || ofViews.Elements.All(item => !types.Of(item!).IsAbsent))
        && ofViews.Elements.Where(item => types.Of(item!) is { IsView: true } || type.Element.IsList && types.Of(item!) is { Kind: JsKind.Array, IsPlain: false }).ToList() is { Count: > 0 } copies
        && copies.TrueForAll(item => !types.TellsCopy(this._model, call, item!, parameter))) {
      var inner = type.Element;
      IrExpr Row(Node item) {
        if (types.Of(item) is { IsView: true } && Spanned(this.Expression(item)) is { Type.IsView: true, Type.Element: var part } partView && part == parts) {
          var copied = new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(parts), [partView]);
          return inner.IsList ? ListOp(IrCollectionOp.ListFromArray, inner, copied) : copied;
        }

        return inner.IsList && types.Of(item) is { Kind: JsKind.Array, IsPlain: false, IsView: false } && this.Expression(item) is { Type: { IsArray: true, Element: var element } } typed && element == parts
          ? ListOp(IrCollectionOp.ListFromArray, inner, typed) : this.Value(item, inner);
      }

      var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(inner), ofViews.Elements.Select(item => Row(item!)).ToList());
      return type.IsList ? ListOp(IrCollectionOp.ListFromArray, type, made) : made;
    }

    if (parameter.IsCoercedOnly && type.IsWord && types.Of(argument) is { IsWord: true, Enum: null } given && !given.Within(type))
      // A value that may be null is ToInt32's 0 there, as the type says once a test has ruled null out (#2642).
      return new IrConvert(type, this.Present(this.Evaluate(argument), argument).Expr, IrConversion.Wrap);

    // A double such a parameter takes is the integer ToInt32 or ToUint32 makes of it, which is all the function sees of it:
    // a fraction is cut and a whole number outside the parameter's range wrapped, as JavaScript does (#2384).
    // One the function tests takes no fraction cut: 0.5 is true where 0 is not.
    // One that may be null or undefined is the number ToNumber makes of it first, 0 and NaN, which both coerce to 0 (#2658).
    if (parameter is { IsCoercedOnly: true, IsTested: false } && (type == IrType.I32 || type == IrType.U32) && types.Of(argument) is { Kind: JsKind.Number, Float: not 0 } number
        && (number.IsAbsent || !number.IsWhole || !number.Within(type)))
      return new IrIntrinsic(type == IrType.I32 ? IrIntrinsicOp.ToInt32 : IrIntrinsicOp.ToUint32, type,
        [number.IsAbsent ? Convert(this.Present(this.Evaluate(argument), argument).Expr, IrType.F64) : this.Float(argument)]);

    // A typed array passed where a list the function only reads is expected is the list of its elements, copied (#2431);
    // so is an Array of its own another call makes a list, and a list passed where an array is is the array of its elements:
    // nobody writes the copy, so nobody sees it is one (#2453).
    if (type.IsList && types.Of(argument) is { Kind: JsKind.Array, IsGrowable: false } own && (parameter.IsCopiedIn || Holds(type, own) && types.OnlyReads(parameter, TypeInference.IsOfBytesOrWords(own)))
        && this.Expression(argument) is { Type.IsArray: true } array) {
      var element = type.Element!;
      // A list of optional numbers, which no array holds, takes every element present (#2732).
      if (element.IsOptional)
        return this.ListCopy(array, type, value => new IrSome(Convert(value, element.Underlying!), element.Missing));

      var copied = array.Type.Element == element ? array : this.Copy(array, IrType.Array(element), value => Convert(value, element));
      return ListOp(IrCollectionOp.ListFromArray, type, copied);
    }

    if (type.IsArray && types.Of(argument) is { Kind: JsKind.Array, IsGrowable: true } list && Holds(type, list) && types.OnlyReads(parameter, TypeInference.IsOfBytesOrWords(list))
        && this.Expression(argument) is { Type.IsList: true } held && held.Type.Element == type.Element)
      return ListOp(IrCollectionOp.ListCopyToArray, held.Type, held);

    // A list or an Array of arrays passed where one of lists the function only reads is expected, or of lists where one of arrays is,
    // is a new one of copies of its elements; so is a literal that spreads such a one: nobody writes the copies, so nobody sees
    // they are (#2759).
    if (type.Element is { Kind: IrTypeKind.Array or IrTypeKind.List } && types.OnlyReadsRows(parameter) && types.Of(argument) is { Kind: JsKind.Array, MayBeNull: false }) {
      if (argument is ArrayExpression { Elements: var items } literal && type.IsList && items.Any(item => item is SpreadElement))
        return this.SpreadList(literal, type, true);

      // A literal of Arrays another place may hold, each a row of a list the function only reads, takes copies of them: nobody
      // writes a copy, so nobody sees it is one (#3827, Shake([pub], n) of asymmetric/hawk.js).
      if (argument is ArrayExpression { Elements: var rows } && type.IsList && rows.All(item => item is not null and not SpreadElement)) {
        var copying = this._copiedRows;
        this._copiedRows = new HashSet<Node>(rows.OfType<Node>(), ReferenceEqualityComparer.Instance);
        try {
          return this.Value(argument, type);
        } finally {
          this._copiedRows = copying;
        }
      }

      if (argument is not ArrayExpression && types.Of(argument).Ir is { } nesting && Renests(nesting, type) && this.Expression(argument) is var nested && Renests(nested.Type, type))
        return this.Renested(nested, type);
    }

    // An array of narrower numbers passed where an array of wider ones the function only reads is expected is the array of its
    // elements in the wider type, copied: nobody writes the copy, so nobody sees it is one (#2519).
    if (type.IsArray && type.Element!.IsNumeric && types.Of(argument) is { Kind: JsKind.Array, IsGrowable: false, IsView: false } narrower && Holds(type, narrower)
        && types.OnlyReads(parameter, TypeInference.IsOfBytesOrWords(narrower)) && this.Expression(argument) is { Type.IsArray: true } narrow && narrow.Type.Element != type.Element)
      return this.Copy(narrow, type, value => Convert(value, type.Element));

    // A BigInt the function only hands to BigInt(…) is the integer the parameter states where it fits; outside it traps.
    if (parameter.IsBigIntOnly && types.Of(argument) is { Kind: JsKind.BigInt, IsAbsent: false } big && type.IsInteger && !type.IsEnum) {
      var fits = !big.IsUnbounded && big.Within(type);
      this.TrapsRange |= !fits;
      return new IrConvert(type, this.Expression(argument), fits ? IrConversion.Wrap : IrConversion.Trap);
    }

    // An argument the function writes is the caller's Array: a copy of wider numbers is taken only of one it reads (#2519).
    var passing = this._passing;
    this._passing = true;
    try {
      return this.Value(argument, type);
    } finally {
      this._passing = passing;
    }
  }

  /// <summary>Whether an argument is lowered, which a function may write through: no copy of wider numbers is taken of it (#2519).</summary>
  private bool _passing;

  /// <summary>The elements of a literal given where a list of rows the callee only reads is expected, which a copy may take (#3827).</summary>
  private HashSet<Node> _copiedRows = [];

  /// <summary>Whether the elements of an array of one type hold every element of another, as a number of a wider type does, an optional one too (#2732).</summary>
  private static bool Holds(IrType array, JsType given)
    => given.Element?.Ir is { } element && (array.Element!.IsOptional ? array.Element.Underlying! : array.Element) is var wanted
      && (element == wanted || element.IsNumeric && wanted.IsNumeric && JsType.Join(given.Element!, JsType.Of(wanted)).Ir == wanted);

  private IrExpr Value(Node node, IrType type) {
    if (this.Diverges(node))
      throw this.NoValue(node);

    // The stores of null, then the null of the type of the place this one goes to (#3711).
    if (this.NullStores(node) is { } stores)
      return new IrBlockValue(stores, this.To(new Typed(AbsentValue, JsType.Null), type, node));

    // Object.freeze(a) is the array it is handed, a literal in the type of the place it goes to (#2343).
    if (node is CallExpression freeze && types.Names.Builtin(freeze) == "Object.freeze")
      return this.Value(this.Frozen(freeze), type);

    // Array.from(a) is a new array of the type of the place it goes to, as [...a] is (#2343).
    if (node is CallExpression from && types.Names.Builtin(from) == "Array.from" && type.Kind is IrTypeKind.Array or IrTypeKind.List)
      return this.ArrayFrom(from, type);

    // new Array(n).fill(v) where an array of a type is expected is an array of that type (#1385), and where a list is, the
    // list of it: nothing else holds the new array (#2391).
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && node is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "fill" }, Object: var filled } } fill
        && types.Of(filled) is { Kind: JsKind.Array, IsGrowable: false, IsView: false } && !this._substitutes.ContainsKey(node) && (type.IsArray || this.IsFresh(node)))
      return type.IsArray ? this.FillValue(fill, type) : ListOp(IrCollectionOp.ListFromArray, type, this.FillValue(fill, IrType.Array(type.Element!)));

    if (type.IsStruct && node is ObjectExpression record && types.Of(record).Kind == JsKind.Record)
      return this.ObjectLiteral(record, type);

    // A choice of array literals and null takes the type of the place it goes to, as each literal would (#1365).
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && node is ConditionalExpression { Consequent: ArrayExpression or NullLiteral, Alternate: ArrayExpression or NullLiteral } literals
        && types.Of(literals).Ir != type && !this.Diverges(literals))
      return new IrConditional(this.Condition(literals.Test), this.Value(literals.Consequent, type), this.Value(literals.Alternate, type));

    // An object literal where a typedef is stated is a new object of its class (#1409).
    if (node is ObjectExpression typed && types.Typedefs.Of(type.ClassType) is { } typedef)
      return this.TypedefLiteral(typed, typedef);

    // A new empty Map or Set takes the key and value types of the place it goes to (#1328).
    if (type.Kind is IrTypeKind.Map or IrTypeKind.Set && node is NewExpression { Callee: Identifier { Name: "Map" or "Set" } keyed, Arguments.Count: 0 } && !this._model.Bindings.ContainsKey(keyed))
      return ListOp(type.Kind == IrTypeKind.Map ? IrCollectionOp.MapNew : IrCollectionOp.SetNew, type);

    if (type.IsList && !this._substitutes.ContainsKey(node)) {
      if (node is ArrayExpression list)
        return this.ListLiteral(list, type);

      if (node is NewExpression { Callee: Identifier { Name: "Array" } constructor, Arguments.Count: 0 } && !this._model.Bindings.ContainsKey(constructor))
        return ListOp(IrCollectionOp.ListNew, type);

      // new Array(n) where a list is expected is a list of n elements: each the value a new array of the length holds, or
      // for elements no array holds - arrays, objects, collections - the null reference (#2341), and for optional numbers a
      // hole, which reads undefined (#2732). One of BigInts and Numbers holds the zero of the first member of its union (#3015).
      if (node is NewExpression { Callee: Identifier { Name: "Array" } sized, Arguments: [not SpreadElement] } length && !this._model.Bindings.ContainsKey(sized))
        return type.Element!.IsNumeric || type.Element == IrType.Bool || type.Element.IsBigInt || type.Element.IsStruct || type.Element.IsString || type.Element.IsFunction
            || IrUnions.Zero(type.Element) is not null
          ? ListOp(IrCollectionOp.ListFromArray, type, this.New(length, IrType.Array(type.Element)))
          : type.Element.IsNullable || type.Element.IsOptional ? new IrCall(this.NullList(type), type, [Convert(this.ArrayLength(length.Arguments[0]), IrType.I32)])
          : throw this.Unsupported(length, $"new Array of a length where a list of {JsType.Spell(type.Element)} is expected");
    }

    if (type.IsArray && !this._substitutes.ContainsKey(node)) {
      if (node is ArrayExpression literal)
        return this.ArrayLiteral(literal, type.Element!);

      if (node is NewExpression { Callee: Identifier { Name: "Array" } constructor } creation && !this._model.Bindings.ContainsKey(constructor))
        return this.New(creation, type);
    }

    return this.To(this.Evaluate(node), type, node);
  }

  /// <summary>
  /// A value in the type of the place it goes to, where that changes nothing: an integer in an
  /// integer type that holds all its values, an integer of up to 32 bits or a binary32 number as the
  /// double it is. The inference made the type of a variable hold what is assigned to it; a type
  /// that JSDoc states does not bend, and a value it does not hold is refused, as is one of another kind.
  /// </summary>
  private IrExpr To(Typed value, IrType type, Node node) {
    // A variant takes a value of any kind it holds, and gives one as ECMA-262 converts it (#1593).
    if (type == IrType.Variant)
      return this.Boxed(value, node);

    if (value.Expr.Type == IrType.Variant)
      return this.Unboxed(value.Expr, type, node);

    // A BigInt or a Number goes into a union as the member of its kind, and comes out of one as the member a place of a type takes (#3015).
    if (value.Expr.Type.IsUnion && type != value.Expr.Type)
      return type.IsUnion ? this.Split(value, member => this.IntoUnion(member, type, node)) : this.FromUnion(value, type, node);

    if (type.IsUnion && !value.Expr.Type.IsUnion)
      return this.IntoUnion(value, type, node);

    if (this.ToOptional(value, type, node) is { } optional)
      return optional;

    var from = value.Expr.Type;
    if (from == type || from.IsAssignableTo(type))
      return value.Expr;

    // An operator that always throws, as one on a BigInt and a Number does (#2755), gives no value: any number the place takes.
    if (this.Throws(value.Expr) is { } never && (type.IsNumeric || type == IrType.Bool || type.IsBigInt))
      return new IrBlockValue(never, this.Mixed(type));

    if (from.IsView && type.IsMemory && from.Element == type.Element)
      return this.Memoried(value.Expr, type, node);

    // A typed array where a view of its elements is expected is the view of all of it, through which a write reaches the array (#2757).
    // One that may be null reaches a view that may be none instead (#2848); one that may be undefined has no such view, and as a view
    // of no elements a test for undefined would miss it.
    if (from.IsArray && (type.IsView || type.IsMemory) && from.Element == type.Element && value.Expr is not IrNull) {
      if (value.Type.IsAbsent)
        throw this.Unsupported(node, $"{value.Type.Describe()} where a view is expected");

      return type.IsMemory ? this.Memoried(AsView(value.Expr), type, node) : AsView(value.Expr);
    }

    if (type.IsStruct && this.Reshaped(value, type, node) is { } reshaped)
      return reshaped;

    // A whole double where JSDoc states an integer that holds its range is that integer; a NaN traps (#1413).
    // An exact integer of a wider range is that integer where it fits and traps where it does not (#1416).
    if (value.Type is { IsWhole: true, IsAbsent: false } whole && type.IsInteger && !type.IsLong && !type.IsEnum && (whole.Within(type) || whole.IsExactInteger)) {
      this.TrapsNaN |= whole.MayBeNaN;
      this.TrapsRange |= !whole.Within(type);
      return new IrConvert(type, value.Expr, IrConversion.Trap);
    }

    // An integer outside the range JSDoc states is that integer where it fits and traps where it does not, as an exact whole double is (#2340),
    // whichever its signedness (#2384); one of which no value fits, a literal past the range, is refused.
    if (value.Type is { IsInteger: true, IsAbsent: false, Enum: null } integer && !integer.Within(type) && type.IsInteger && !type.IsEnum && from.IsInteger && from.IsLong == type.IsLong
        && integer.High >= IrOperators.Minimum(type) && integer.Low <= IrOperators.Maximum(type)) {
      this.TrapsRange = true;
      return new IrConvert(type, value.Expr, IrConversion.Trap);
    }

    // A Number that may have a fraction where JSDoc states an integer is checked where it enters, a stated contract (ADR 0300, #2339):
    // the integer where it is one of the type, a RangeError for a fraction or a NaN, 'integer overflow' outside the type.
    if (value.Type is { Kind: JsKind.Number, IsAbsent: false, Float: not 0 } && type.IsInteger && !type.IsLong && !type.IsEnum) {
      this.TrapsFraction = true;
      return new IrConvert(type, this.Integral(value, node), IrConversion.Trap);
    }

    // A new array where a list is expected is the list of its elements: nothing else holds the array, so no one sees the copy (#2387).
    // A new array of integers - whole doubles among them - every one of which the expected element type holds is an array of
    // that type, copied element by element: nothing else holds the array, so no one sees the copy (#2391).
    // One of integers the expected element type does not hold is copied the same way, each element trapping where it does not fit, as a
    // single integer outside a stated type does (#2340, #2498): a list made by pushes as well as an Array; a typed array keeps the type it has.
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && type.Element is { IsInteger: true, IsEnum: false } wanted && from.Kind is IrTypeKind.Array or IrTypeKind.List
        && from.Element is { IsNumeric: true, IsEnum: false } given && given != wanted && value.Type.Element is { IsExactInteger: true } elements
        && (elements.Within(wanted) || value.Type.IsPlain && given.IsInteger && given.IsLong == wanted.IsLong) && value.Expr is not (IrNull or IrConditional) && this.IsFresh(node)) {
      var fits = elements.Within(wanted);
      this.TrapsRange |= !fits;
      var array = from.IsArray ? value.Expr : ListOp(IrCollectionOp.ListCopyToArray, from, value.Expr);
      var copied = this.Copy(array, IrType.Array(wanted), element => fits ? Convert(element, wanted) : new IrConvert(wanted, element, IrConversion.Trap));
      return type.IsArray ? copied : ListOp(IrCollectionOp.ListFromArray, type, copied);
    }

    // A new list or Array of narrower numbers where one of doubles is expected is one of those doubles, converted element by element:
    // nothing else holds it, so no one sees the copy (#2428).
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && type.Element == IrType.F64 && from.Kind == type.Kind && from.Element is { IsNumeric: true, IsLong: false, IsEnum: false } narrower
        && narrower != IrType.F64 && value.Expr is not (IrNull or IrConditional) && this.IsFresh(node))
      return type.IsArray ? this.Copy(value.Expr, type, element => Convert(element, IrType.F64))
        : ListOp(IrCollectionOp.ListFromArray, type, this.Copy(ListOp(IrCollectionOp.ListCopyToArray, from, value.Expr), IrType.Array(IrType.F64), element => Convert(element, IrType.F64)));

    // A new array or list of 64-bit BigInts where one of BigInts of any magnitude is expected is one of those BigInts, converted element
    // by element (#2575): nothing else holds it, so no one sees the copy - BLAKE2B_IV.slice() where a field states BigInt[].
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && type.Element is { IsBigInt: true } wide && from.Kind is IrTypeKind.Array or IrTypeKind.List
        && from.Element is { IsLong: true, IsEnum: false } && (value.Expr is IrNull || value.Type.Element is { Kind: JsKind.BigInt }) && this.IsFresh(node)) {
      // A choice is the choice of the copies of its branches, and null stays null.
      if (value.Expr is IrNull)
        return new IrNull(type);
      if ((node, value.Expr) is (ConditionalExpression choice, IrConditional chosen))
        return new IrConditional(chosen.Condition, this.To(new Typed(chosen.WhenTrue, types.Of(choice.Consequent)), type, choice.Consequent),
          this.To(new Typed(chosen.WhenFalse, types.Of(choice.Alternate)), type, choice.Alternate));

      var words = from.IsArray ? value.Expr : ListOp(IrCollectionOp.ListCopyToArray, from, value.Expr);
      var widened = this.Copy(words, IrType.Array(wide), element => Convert(element, wide));
      return type.IsArray ? widened : ListOp(IrCollectionOp.ListFromArray, type, widened);
    }

    // A new array or list of values of one kind where one of variants is expected is one of those values, each in a variant (#4159):
    // nothing else holds it, so no one sees the copy.
    if (this.IntoVariants(value, type, node) is { } variants)
      return variants;

    // A choice is the choice of the lists of its branches, and null stays null.
    if (type.IsList && from.IsArray && from.Element == type.Element && this.IsFresh(node))
      return (node, value.Expr) switch {
        (_, IrNull) => new IrNull(type),
        (ConditionalExpression choice, IrConditional chosen) => new IrConditional(chosen.Condition,
          this.To(new Typed(chosen.WhenTrue, types.Of(choice.Consequent)), type, choice.Consequent),
          this.To(new Typed(chosen.WhenFalse, types.Of(choice.Alternate)), type, choice.Alternate)),
        _ => ListOp(IrCollectionOp.ListFromArray, type, value.Expr)
      };

    // An Array another place may hold where a list is expected is copied into a list of its elements at the boundary (#2571):
    // a list of the same elements, or of wider numbers each element converts to; a write through either is not seen through the other.
    // So is an Array or a list of narrower numbers where one of wider numbers is expected, which a hint widened (#2569).
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && from.Kind is IrTypeKind.Array or IrTypeKind.List && !from.IsView && value.Expr is not IrNull
        && from.Element is { IsEnum: false } held && type.Element is { IsEnum: false } listed
        && (type.IsList && listed.IsOptional ? listed.Underlying! : listed) is var present
        && (type.IsList && from.IsArray && held == listed || held != listed && (type.IsList && from.IsArray || !this._passing) && held.IsNumeric && !held.IsLong && present.IsNumeric && !present.IsLong
          && (present == IrType.F64 || held.IsInteger && present.IsInteger && IrOperators.Contains(present, held)))) {
      // A typed array enters a list as a copy only where no other holder writes it after (#2688): a write through the copy would
      // be seen through the typed array in JavaScript. An array JSDoc states, which its calls may give as either, is copied as an
      // Array is (#2571).
      if (type.IsList && value.Type is { Kind: JsKind.Array, IsPlain: false, IsStated: false } && !this.IsFresh(node) && !this.IsMoved(node) && !this._copiedRows.Contains(node))
        throw this.Unsupported(node, $"{value.Type.Describe()} another place may hold where a list is expected");

      this.CopiesArray = true;
      IrExpr Copied(IrExpr given) {
        var array = from.IsArray ? given : ListOp(IrCollectionOp.ListCopyToArray, from, given);
        // A list of optional numbers, which no array holds, takes every element present (#2732).
        if (listed.IsOptional)
          return this.ListCopy(array, type, element => new IrSome(Convert(element, present), listed.Missing));

        var converted = held == listed ? array : this.Copy(array, IrType.Array(listed), element => Convert(element, listed));
        return type.IsArray ? converted : ListOp(IrCollectionOp.ListFromArray, type, converted);
      }

      if (!value.Type.MayBeNull)
        return Copied(value.Expr);

      // null stays null.
      var into = new List<IrStmt>();
      var once = this.Once(value.Expr, into);
      var made = new IrConditional(new IrIsNull(once), new IrNull(type), Copied(once));
      return into.Count == 0 ? made : new IrBlockValue(new IrBlock(into), made);
    }

    // A new list of arrays a slice or a concat makes where a variable of lists is declared, or of lists where one of arrays is, is a
    // new one of copies of its rows where nobody writes the rows of the one or the other: nobody sees they are copies (#2810).
    if (Renests(from, type) && types.OnlyReadsRowsOf(node, this._model))
      return this.Renested(value.Expr, type);

    // Every BigInt is an arbitrary-precision integer.
    if (type.IsBigInt && value.Type.Kind == JsKind.BigInt)
      return Convert(value.Expr, type);

    // A BigInt of no bound where JSDoc states a 64-bit integer is that integer where it fits and traps where it does not, as a Number is (#2340).
    if (type.IsLong && !type.IsEnum && value.Type is { Kind: JsKind.BigInt, IsAbsent: false } && from.IsBigInt) {
      this.TrapsRange = true;
      return new IrConvert(type, value.Expr, IrConversion.Trap);
    }

    // A new list or Array of objects of a class where one of a class it derives from is expected is one of those objects, typed as
    // that class: KAT.map(entry => ({ text, input, … })) where this.tests states TestCase[]. Nothing else holds it, so nobody sees the copy (#2791).
    if (type.Kind is IrTypeKind.Array or IrTypeKind.List && from.Kind is IrTypeKind.Array or IrTypeKind.List && from.Element is { IsObject: true } derived
        && type.Element is { IsObject: true } based && derived != based && derived.IsAssignableTo(based) && value.Expr is not IrNull) {
      // So is one a local the function fills and then hands over, using it no more (#3130): the copy is the one list left.
      if (this.IsFresh(node) || this.IsMoved(node))
        return this.Upcast(value.Expr, type);

      // Any other place keeps its list: a write through either would not be seen through the other.
      if ((node switch { Identifier { Name: var local } => local, MemberExpression field => Binder.KeyOf(field), _ => null }) is { } place)
        throw this.Unsupported(node, $"{place}, a {JsType.Spell(from)} another place may hold, where {JsType.Spell(type)} is expected");
    }

    var exact = value.Type.Kind is JsKind.Number or JsKind.BigInt && type.IsNumeric && (type.IsInteger
      ? value.Type.Float == 0 && !value.Type.IsUnbounded && value.Type.Within(type) && from.IsLong == type.IsLong
      : type == IrType.F64 && value.Type.Kind == JsKind.Number);
    // The undefined of a call that returns nothing, where the IR has no expression for the call and its value.
    if (from == IrType.Void && value is { Type.Kind: JsKind.Undefined, Expr: not IrNull })
      throw this.Unsupported(node, $"the undefined of {types.Text(node)} inside an expression");

    return exact ? Convert(value.Expr, type) : throw this.Unsupported(node, $"{JsType.Spell(value.Type.Ir ?? from)} where {JsType.Spell(type)} is expected");
  }

  /// <summary>
  /// Whether an expression makes a new array nothing else holds: a literal, <c>new</c>, a copy -
  /// <c>slice</c>, <c>concat</c>, <c>map</c>, <c>filter</c>, <c>Array.from</c> - <c>null</c>, one filled, a choice
  /// between such, or a call of a function of the file - a function, a function called where it is
  /// written, a method of <c>this</c> of every class that has one of that name - every <c>return</c> of
  /// which is one, or a local variable such an expression starts that the function hands to nothing (#2387).
  /// </summary>
  private bool IsFresh(Node node, HashSet<Node>? seen = null) {
    switch (node) {
      case ArrayExpression or NewExpression or NullLiteral:
        return true;
      case ConditionalExpression choice:
        return this.IsFresh(choice.Consequent, seen) && this.IsFresh(choice.Alternate, seen);
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "slice" or "concat" or "map" or "filter" } } }:
        return true;
      case CallExpression call when types.Names.Builtin(call) == "Array.from":
        return true;
      // fill gives back the array it fills.
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "fill" } } filled }:
        return this.IsFresh(filled.Object, seen);
      case CallExpression { Callee: FunctionExpression or ArrowFunctionExpression } call:
        return this.ReturnsFresh((IFunction)call.Callee, seen);
      case CallExpression { Callee: MemberExpression { Object: ThisExpression } member } when Binder.KeyOf(member) is { } key:
        var methods = types.Names.Classes.Values.Select(type => type.OwnMember(MemberKind.Method, key)).OfType<Candidate>().ToList();
        return methods.Count > 0 && methods.TrueForAll(method => this.ReturnsFresh(method.Function, seen));
      case CallExpression call when types.Names.Callee(call.Callee) is { } callee:
        return this.ReturnsFresh(callee.Function, seen);
      default:
        return false;
    }
  }

  /// <summary>Whether every <c>return</c> of a function gives a new array nothing else holds; a function already being asked about counts as one.</summary>
  private bool ReturnsFresh(IFunction function, HashSet<Node>? seen) {
    seen ??= [];
    if (!seen.Add((Node)function))
      return true;

    if (function.Body is not FunctionBody body)
      return this.IsFresh(function.Body, seen);

    var returns = new List<ReturnStatement>();
    Returns(body, returns);
    return returns.Count > 0 && returns.TrueForAll(returned => returned.Argument is { } argument
      && (this.IsFresh(argument, seen) || argument is Identifier local && this.IsFreshLocal(local.Name, function, seen)));
  }

  /// <summary>
  /// Whether a variable of a function is one declaration started with a new array, which the function only
  /// indexes, measures, grows, copies or iterates and returns: no other place ever holds it.
  /// </summary>
  private bool IsFreshLocal(string name, IFunction function, HashSet<Node> seen) {
    if (function.Params.Any(parameter => parameter is Identifier { Name: var named } && named == name))
      return false;

    var declarators = new List<VariableDeclarator>();
    var escapes = false;
    Visit((Node)function.Body, null);
    return !escapes && declarators is [{ Init: { } start }] && this.IsFresh(start, seen);

    void Visit(Node node, Node? parent) {
      if (node is VariableDeclarator { Id: Identifier { Name: var declared } } declarator && declared == name) {
        declarators.Add(declarator);
        if (declarator.Init is { } init)
          Visit(init, declarator);

        return;
      }

      // A function inside that names it could hand it on whenever it runs.
      if (node is IFunction) {
        escapes |= Names(node, name);
        return;
      }

      if (node is Identifier { Name: var used } identifier && used == name)
        escapes |= !Contained(identifier, parent);

      foreach (var child in node.ChildNodes)
        Visit(child, node);
    }
  }

  /// <summary>
  /// Whether a typed array a local holds is handed over where a list is expected (#2688): the local is one declaration started with a new
  /// array, which no function inside names; up to the hand-over the function reads and writes its elements and hands it only to functions
  /// that only read it, after it the function reads no more than its length. The list made of it is then the one place its elements live.
  /// </summary>
  private bool IsMoved(Node node) {
    if (node is not Identifier { Name: var name } handed || this._model.Bindings.GetValueOrDefault(node) is not Variable { IsParameter: false } local)
      return false;

    var declared = new List<VariableDeclarator>();
    var loops = new List<Node>();
    Node[] around = [];
    Node[] made = [];
    var writes = new List<Node[]>();
    var moved = true;
    Visit((Node)this._model.Candidate.Function.Body, null, null);
    // A write in a loop around the hand-over that does not make the array anew runs after it as well.
    return moved && declared is [{ Init: { } start }] && this.IsFresh(start) && writes.TrueForAll(loop => !loop.Intersect(around.Except(made)).Any());

    void Visit(Node visited, Node? parent, Node? above) {
      if (visited is VariableDeclarator { Id: Identifier { Name: var named } } declarator && named == name) {
        declared.Add(declarator);
        made = [.. loops];
        if (declarator.Init is { } init)
          Visit(init, declarator, parent);

        return;
      }

      // A function inside that names it could hand it on whenever it runs.
      if (visited is IFunction) {
        moved &= !Names(visited, name);
        return;
      }

      if (visited == handed) {
        around = [.. loops];
        return;
      }

      if (visited is Identifier { Name: var used } use && used == name && this._model.Bindings.GetValueOrDefault(use) == local)
        moved &= this.Kept(use, parent, above, handed, loops, writes);

      var loop = visited is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement;
      if (loop)
        loops.Add(visited);

      foreach (var child in visited.ChildNodes)
        Visit(child, visited, parent);

      if (loop)
        loops.RemoveAt(loops.Count - 1);
    }
  }

  /// <summary>
  /// Whether a use of a typed array a local holds leaves it the local's own (<see cref="IsMoved"/>): a read of the length anywhere, since
  /// neither side may change it, or before the hand-over - noted with the loops around it, which run after it as well - a read or write of
  /// an element, or an argument of a function that only reads it. Anything later would see the local's array, not the list's copy.
  /// </summary>
  private bool Kept(Identifier use, Node? parent, Node? above, Node handed, List<Node> loops, List<Node[]> writes) {
    switch (parent) {
      case MemberExpression { Computed: true } element when element.Object == use:
        writes.Add([.. loops]);
        return use.End <= handed.Start
          && above is not (UnaryExpression { Operator: Operator.Delete } or ForInStatement or ForOfStatement or ArrayPattern or ObjectPattern or Acornima.Ast.Property or AssignmentPattern or RestElement);
      // Growing or shrinking it before the hand-over, as a list of objects a constructor fills is (#3130).
      case MemberExpression { Computed: false, Property: Identifier { Name: "push" or "pop" or "shift" or "unshift" } } grown when grown.Object == use && above is CallExpression grow && grow.Callee == parent:
        writes.Add([.. loops]);
        return use.End <= handed.Start;
      case MemberExpression { Computed: false, Property: Identifier { Name: "length" } } measured when measured.Object == use:
        return !(above is AssignmentExpression written && written.Left == parent || above is UpdateExpression stepped && stepped.Argument == parent);
      case CallExpression call when call.Arguments.ToList().IndexOf(use) is var index and >= 0:
        writes.Add([.. loops]);
        var callees = this.Callees(call);
        return use.End <= handed.Start && callees.Count > 0
          && callees.TrueForAll(callee => types.ModelOf(callee).Parameters.ElementAtOrDefault(index) is { } parameter && types.OnlyReads(parameter));
      default:
        return false;
    }
  }

  /// <summary>The functions of the file a call may call: the function it names, or every method of the name for a method of <c>this</c>.</summary>
  private List<Candidate> Callees(CallExpression call) {
    if (call.Callee is MemberExpression { Object: ThisExpression } member && Binder.KeyOf(member) is { } key)
      return types.Names.Classes.Values.Select(type => type.OwnMember(MemberKind.Method, key)).OfType<Candidate>().ToList();

    return types.Names.Callee(call.Callee) is { } callee ? [callee] : [];
  }

  /// <summary>Whether a node or one inside it is an identifier of a name.</summary>
  private static bool Names(Node node, string name) => node is Identifier { Name: var used } && used == name || node.ChildNodes.Any(child => Names(child, name));

  /// <summary>Whether a use of a local array keeps it where it is: an element, its length, a method that copies, grows or reads it, a loop over it, a return.</summary>
  private static bool Contained(Identifier use, Node? parent) => parent switch {
    MemberExpression { Computed: true } element => element.Object == use,
    MemberExpression { Property: Identifier { Name: "length" or "push" or "pop" or "shift" or "unshift" or "slice" or "concat" or "indexOf" or "includes" or "join" or "map" or "filter" or "forEach" } } member => member.Object == use,
    ForOfStatement loop => loop.Right == use,
    ReturnStatement => true,
    _ => false
  };

  /// <summary>The <c>return</c> statements of a body, those of the functions inside it left out.</summary>
  private static void Returns(Node node, List<ReturnStatement> into) {
    foreach (var child in node.ChildNodes) {
      if (child is ReturnStatement returned)
        into.Add(returned);
      else if (child is not IFunction)
        Returns(child, into);
    }
  }

  /// <summary>
  /// Converts between numeric types; a constant is converted here. An enum converts through its
  /// underlying type, and a member of one stays the member, read as its number: <c>(int)X.A</c>.
  /// </summary>
  private static IrExpr Convert(IrExpr value, IrType type) {
    if (value.Type == type)
      return value;

    if (value.Type.IsEnum)
      return Convert(new IrConvert(value.Type.Integral, value), type);

    // Only members of the enum, and literals equal to one, reach a place of an enum: constants.
    if (type.IsEnum)
      return new IrConst(type, ((IrConst)Convert(value, type.Integral)).Value);

    if (value is IrConst { Type.IsInteger: true } whole && type.IsBigInt)
      return new IrBigConst(whole.Type.IsSigned ? whole.Value : (ulong)whole.Value);

    if (value is IrConst { Type.IsInteger: true } constant)
      return new IrConst(type, type.IsInteger ? IrOperators.Wrap(type, constant.Value) : IrOperators.Bits(type, constant.Value));

    return new IrConvert(type, value);
  }

}
