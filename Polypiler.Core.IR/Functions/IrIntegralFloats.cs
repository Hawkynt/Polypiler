using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Polypiler.Core.IR;

/// <summary>
/// O0030, the integral floating-point numbers as integers (#264).
/// <para>
/// The expression trees: a conversion of an <c>f64</c> expression to an integer, and a comparison of
/// two, whose every leaf is an integer made a float or a constant without a fraction, and whose every
/// node is <c>+</c>, <c>-</c>, <c>*</c>, a negation, a choice or a remainder by a divisor that cannot be
/// 0, is computed in the integer type a target gives instead. Each value of such a tree, every partial
/// result included, lies by its interval inside <c>±2^53</c>, where a double holds every integer
/// exactly, so the float operation rounded nothing and the integer operation gives the same number. A
/// remainder of doubles has the sign of the dividend, as the IR's integer remainder; a zero of either
/// sign converts to the integer 0 and compares equal to 0, so the sign of a zero, the one thing the
/// integers lose, is never seen. The conversion keeps its contract, which an integer outside the type
/// meets as the float did. An integer leaf has the interval of its type, of at most 32 bits, unless it
/// is one of the webs below, whose intervals are proven.
/// </para>
/// <para>
/// The webs: a float variable of a function that only its declaration and its assignments write, each
/// with the value of such a tree, holds the integers of the interval the assignments give one another,
/// found to a fixed point. When every read of it is part of such a tree - converted, compared with
/// another, or the value of a variable of the web - it becomes an integer, its reads integers made
/// floats; so a negative zero it may hold is never seen either. A function returning
/// a float whose float parameters it never writes, and whose every result is such a tree, gains a copy
/// that takes and returns integers: each call whose float arguments are trees calls the copy, whose
/// parameters have the union of their intervals; the function stays for every other caller. The
/// integers are the target's bigints, or the 32-bit or 64-bit integers holding the interval.
/// </para>
/// </summary>
public static class IrIntegralFloats {

  /// <summary>The largest magnitude every value of a tree keeps: below it a double holds every integer.</summary>
  private static readonly BigInteger Limit = BigInteger.One << 53;

  /// <summary>The most rounds a web of variables takes to settle before the variables still growing leave it.</summary>
  private const int Rounds = 16;

  /// <summary>The module with the integral float expressions in it computed as integers; the module itself when it has none.</summary>
  /// <param name="module">The module.</param>
  /// <param name="integer">The integer type the trees are computed in: <see cref="IrType.BigInt"/> or <see cref="IrType.I64"/>.</param>
  /// <returns>The module.</returns>
  public static IrModule Lower(IrModule module, IrType integer) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentNullException.ThrowIfNull(integer);
    if (integer != IrType.BigInt && integer != IrType.I64)
      throw new ArgumentException("The trees are computed in a bigint or a 64-bit integer.", nameof(integer));

    // A variable passed to a call stays an integer only where the call becomes one of a copy: a function
    // relied on that gains none is left out and the module lowered again, so a second lowering finds nothing to do.
    IReadOnlySet<string>? allowed = null;
    while (true) {
      var lowering = new Lowering(integer, allowed);
      var lowered = lowering.Module(module);
      if (lowering.Relied.IsSubsetOf(lowering.Gained))
        return lowered;

      allowed = lowering.Gained.Where(name => allowed?.Contains(name) ?? true).ToHashSet(StringComparer.Ordinal);
    }
  }

  /// <summary>
  /// The interval of an integral tree, with every partial result inside <see cref="Limit"/>, whose leaves a lookup may know: the float variables of a web, which
  /// are no leaves without it, and the integers of a web, which otherwise have their type's interval when
  /// it is of at most 32 bits.
  /// </summary>
  private static (BigInteger Low, BigInteger High)? Range(IrExpr expression, Func<IrExpr, (BigInteger, BigInteger)?> known) {
    var range = expression switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true } or { IsBigInt: true } } leaf } => known(leaf) ?? Of32(leaf.Type),
      IrLocalRef { Type.Kind: IrTypeKind.F64 } reference => known(reference),
      IrConst { Type.Kind: IrTypeKind.F64 } constant => Integral(BitConverter.Int64BitsToDouble(constant.Value)),
      IrUnary { Op: IrUnaryOp.Negate, Operand: var operand } => Range(operand, known) is var (low, high) ? (-high, -low) : null,
      IrConditional { Type.Kind: IrTypeKind.F64 } choice => Union(Range(choice.WhenTrue, known), Range(choice.WhenFalse, known)),
      IrBinary { Type.Kind: IrTypeKind.F64 } binary => Binary(binary, known),
      _ => null
    };
    return range is var (lowest, highest) && BigInteger.Abs(lowest) < Limit && BigInteger.Abs(highest) < Limit ? range : null;
  }

  private static (BigInteger Low, BigInteger High)? Binary(IrBinary binary, Func<IrExpr, (BigInteger, BigInteger)?> known) {
    if (Range(binary.Left, known) is not var (a, b) || Range(binary.Right, known) is not var (c, d))
      return null;

    switch (binary.Op) {
      case IrBinaryOp.Add:
        return (a + c, b + d);
      case IrBinaryOp.Subtract:
        return (a - d, b - c);
      case IrBinaryOp.Multiply:
        BigInteger[] products = [a * c, a * d, b * c, b * d];
        return (products.Min(), products.Max());
      case IrBinaryOp.Remainder when c > 0 || d < 0:
        // |r| < |divisor|, with the sign of the dividend.
        var most = BigInteger.Max(BigInteger.Abs(c), BigInteger.Abs(d)) - 1;
        return (a >= 0 ? BigInteger.Zero : BigInteger.Max(-most, a), b <= 0 ? BigInteger.Zero : BigInteger.Min(most, b));
      case IrBinaryOp.Divide when Exact(binary) is { } divisor:
        // Every dividend is a multiple of the divisor: the quotient is exact, and truncating its bounds keeps them outside it.
        return divisor > 0 ? (a / divisor, b / divisor) : (b / divisor, a / divisor);
      default:
        return null;
    }
  }

  /// <summary>The divisor of a division that leaves no remainder: a constant integer other than zero that divides every value of the dividend.</summary>
  private static BigInteger? Exact(IrBinary division)
    => division.Right is IrConst { Type.Kind: IrTypeKind.F64 } constant && Integral(BitConverter.Int64BitsToDouble(constant.Value)) is var (divisor, _)
      && !divisor.IsZero && (Multiple(division.Left) % divisor).IsZero ? divisor : null;

  /// <summary>
  /// A number every value of an integral tree is a multiple of (zero for a tree that is always zero): a
  /// constant of itself, a sum or difference of what both operands are, a product of the two, and of two
  /// at least where one factor is the other plus or minus an odd constant, for one of two numbers next to
  /// each other is even; a remainder or a quotient by a constant keeps what it can.
  /// </summary>
  private static BigInteger Multiple(IrExpr expression) => expression switch {
    IrConst { Type.Kind: IrTypeKind.F64 } constant when Integral(BitConverter.Int64BitsToDouble(constant.Value)) is var (value, _) => BigInteger.Abs(value),
    IrUnary { Op: IrUnaryOp.Negate } negation => Multiple(negation.Operand),
    IrConditional choice => BigInteger.GreatestCommonDivisor(Multiple(choice.WhenTrue), Multiple(choice.WhenFalse)),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } sum => BigInteger.GreatestCommonDivisor(Multiple(sum.Left), Multiple(sum.Right)),
    IrBinary { Op: IrBinaryOp.Multiply } product => Neighbours(product.Left, product.Right) || Neighbours(product.Right, product.Left)
      ? Even(Multiple(product.Left) * Multiple(product.Right))
      : Multiple(product.Left) * Multiple(product.Right),
    IrBinary { Op: IrBinaryOp.Remainder } remainder => BigInteger.GreatestCommonDivisor(Multiple(remainder.Left), Multiple(remainder.Right)),
    IrBinary { Op: IrBinaryOp.Divide } quotient when Exact(quotient) is { } divisor => Multiple(quotient.Left) / BigInteger.Abs(divisor),
    _ => BigInteger.One
  };

  /// <summary>Whether one operand is the other plus or minus an odd constant.</summary>
  private static bool Neighbours(IrExpr value, IrExpr other) => other is IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract } shifted
    && ((Equals(shifted.Left, value) && Odd(shifted.Right)) || (shifted.Op == IrBinaryOp.Add && Equals(shifted.Right, value) && Odd(shifted.Left)));

  private static bool Odd(IrExpr expression) => expression is IrConst { Type.Kind: IrTypeKind.F64 } constant
    && Integral(BitConverter.Int64BitsToDouble(constant.Value)) is var (value, _) && !value.IsEven;

  /// <summary>The least multiple of two that a number is a divisor of; zero stays zero.</summary>
  private static BigInteger Even(BigInteger multiple) => multiple.IsEven ? multiple : multiple * 2;

  private static (BigInteger, BigInteger)? Union((BigInteger Low, BigInteger High)? left, (BigInteger Low, BigInteger High)? right)
    => left is var (a, b) && right is var (c, d) ? (BigInteger.Min(a, c), BigInteger.Max(b, d)) : null;

  /// <summary>Whether an interval lies inside the values of an integer type of fixed width.</summary>
  private static bool Inside((BigInteger Low, BigInteger High) range, IrType type) => Of(type) is var (least, most) && range.Low >= least && range.High <= most;

  private static (BigInteger, BigInteger) Of(IrType type) => type.IsSigned
    ? (-(BigInteger.One << (type.Bits - 1)), (BigInteger.One << (type.Bits - 1)) - 1)
    : (BigInteger.Zero, (BigInteger.One << type.Bits) - 1);

  /// <summary>The interval of an integer type of at most 32 bits; <see langword="null"/> for a wider one, whose values a double may round.</summary>
  private static (BigInteger, BigInteger)? Of32(IrType type) => type is { Bits: <= 32 } && type != IrType.BigInt ? Of(type) : null;

  private static (BigInteger, BigInteger)? Integral(double value) {
    if (!double.IsFinite(value) || Math.Truncate(value) != value || Math.Abs(value) >= 9007199254740992.0)
      return null;

    var integral = new BigInteger(value);
    return (integral, integral);
  }

  /// <summary>
  /// Whether an integral tree may be a negative zero, the one value its integer does not hold: a constant
  /// <c>-0</c>, a negation of what may be <c>+0</c>, a product of what may be zero with what may be
  /// negative or of a negative zero, a quotient of a zero, a remainder of a dividend that may be
  /// negative, a sum or difference of two zeros of the right signs; an integer made a float never is.
  /// </summary>
  private static bool NegativeZero(IrExpr expression, Func<IrExpr, (BigInteger, BigInteger)?> known, Func<IrExpr, bool> signed) {
    bool Zero(IrExpr operand) => Range(operand, known) is var (low, high) && low <= 0 && high >= 0;
    bool Negative(IrExpr operand) => (Range(operand, known) is var (low, _) && low < 0) || NegativeZero(operand, known, signed);
    return expression switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand: var leaf } => signed(leaf),
      IrLocalRef reference => signed(reference),
      IrConst constant => constant.Value == BitConverter.DoubleToInt64Bits(-0.0),
      IrUnary unary => Zero(unary.Operand),
      IrConditional choice => NegativeZero(choice.WhenTrue, known, signed) || NegativeZero(choice.WhenFalse, known, signed),
      IrBinary { Op: IrBinaryOp.Add } sum => NegativeZero(sum.Left, known, signed) && NegativeZero(sum.Right, known, signed),
      IrBinary { Op: IrBinaryOp.Subtract } difference => NegativeZero(difference.Left, known, signed) && Zero(difference.Right),
      // A zero times a negative number, or a negative zero times anything not negative.
      IrBinary { Op: IrBinaryOp.Multiply } product => (Zero(product.Left) && Negative(product.Right)) || (Zero(product.Right) && Negative(product.Left))
        || NegativeZero(product.Left, known, signed) || NegativeZero(product.Right, known, signed),
      // +0 divided by a negative divisor is -0, and -0 by a positive one.
      IrBinary { Op: IrBinaryOp.Divide } quotient => Exact(quotient)!.Value.Sign < 0 ? Zero(quotient.Left) : NegativeZero(quotient.Left, known, signed),
      // The remainder, the last node an integral tree has.
      _ => Negative(((IrBinary)expression).Left)
    };
  }

  /// <summary>
  /// For each operand of an expression, whether the sign of a zero it has can be seen: not by a conversion
  /// to an integer, ECMA-262's <c>ToInt32</c> and <c>ToUint32</c> among them, nor by a comparison, and through <c>+</c>, <c>-</c>, <c>*</c>, a remainder, a
  /// dividend, a negation and the branches of a choice only as far as the expression's own; by every
  /// other operation.
  /// </summary>
  /// <param name="expression">The expression.</param>
  /// <param name="hidden">Whether the sign of a zero the expression has is unseen.</param>
  /// <param name="integral">
  /// Whether an expression is an integral tree, which asks of a comparison that both sides be one: then
  /// an operand is hidden only where the integers compute it, a float read where none needs it.
  /// </param>
  /// <returns>Whether it is unseen in each operand, in the order of <see cref="IrTree.Operands"/>.</returns>
  private static bool[] Hidden(IrExpr expression, bool hidden, Func<IrExpr, bool>? integral = null) => expression switch {
    IrConvert { Type: { IsInteger: true } or { IsBigInt: true }, Operand.Type.Kind: IrTypeKind.F64 } => [true],
    IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 }] } => [true],
    IrBinary {
      Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual,
      Left.Type.Kind: IrTypeKind.F64
    } comparison => integral is null || (integral(comparison.Left) && integral(comparison.Right)) ? [true, true] : [false, false],
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Remainder, Type.Kind: IrTypeKind.F64 } => [hidden, hidden],
    // A zero dividend gives a zero of some sign, a zero divisor an infinity of its sign, which nothing hides.
    IrBinary { Op: IrBinaryOp.Divide, Type.Kind: IrTypeKind.F64 } => [hidden, false],
    IrUnary { Op: IrUnaryOp.Negate, Type.Kind: IrTypeKind.F64 } => [hidden],
    IrConditional { Type.Kind: IrTypeKind.F64 } => [false, hidden, hidden],
    IrBlockValue => [hidden],
    _ => [.. IrTree.Operands(expression).Select(_ => false)]
  };

  /// <summary>Whether the sign of a zero a statement's own expressions have is unseen: a value thrown away, or a result whose callers do not see it.</summary>
  private static bool Hidden(IrStmt statement, bool results) => statement switch {
    IrExprStmt => true,
    IrReturn => results,
    _ => false
  };

  /// <summary>
  /// The variables among some whose reads show the sign of a zero, outside lambdas, a variable made an
  /// integer read as an integer made a float. The value of a variable of the web is no such place: if it
  /// may be a negative zero, the variable is watched itself, and if it may not, the sign of a zero read
  /// changes none of its values. Given a set for them, the variables passed as they are to a call of a
  /// function or a method that may gain an integer copy go there instead, and the function into the set
  /// of those relied on: the float made of the integer is the value passed, the sign of a zero aside, and
  /// the call may become one of the copy.
  /// </summary>
  private static HashSet<IrLocal> Exposed(IrBlock body, IReadOnlySet<IrLocal> watched, bool results, IReadOnlySet<IrLocal>? web = null, Func<IrExpr, bool>? integral = null,
    HashSet<IrLocal>? passed = null, Func<string, bool>? copyable = null, HashSet<string>? relied = null) {
    var exposed = new HashSet<IrLocal>();
    if (watched.Count == 0)
      return exposed;

    foreach (var statement in Statements(body, false)) {
      var hidden = Hidden(statement, results) || (web is not null && statement is IrAssign { Local: var assigned } && web.Contains(assigned))
        || (web is not null && statement is IrDeclare { Local: var declared } && web.Contains(declared));
      foreach (var expression in IrTree.Expressions(statement))
        Walk(expression, hidden);
    }

    return exposed;

    void Walk(IrExpr expression, bool hidden) {
      var read = expression switch { IrLocalRef reference => reference.Local, IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrLocalRef reference } => reference.Local, _ => null };
      if (read is not null && watched.Contains(read)) {
        if (!hidden)
          exposed.Add(read);
        return;
      }

      if (expression is IrLambda)
        return;

      if (passed is not null && expression is IrCall or IrMethodCall) {
        var (callee, target, arguments) = expression is IrMethodCall method ? (method.Method.Function, method.Target, method.Arguments) : (((IrCall)expression).Function, null, ((IrCall)expression).Arguments);
        if (copyable!(callee)) {
          if (target is not null)
            Walk(target, false);
          foreach (var argument in arguments)
            if (argument is IrLocalRef { Local: var given } && watched.Contains(given)) {
              passed.Add(given);
              relied!.Add(callee);
            } else {
              Walk(argument, false);
            }
          return;
        }
      }

      var operands = IrTree.Operands(expression);
      var flags = Hidden(expression, hidden, integral);
      for (var index = 0; index < operands.Count; ++index)
        Walk(operands[index], flags[index]);
    }
  }

  /// <summary>Every statement of a body, those of its blocks, its block values and, when asked, its lambdas included.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block, bool lambdas = true) {
    foreach (var statement in block.Statements) {
      yield return statement;
      var nested = statement is IrBlock inner ? [inner] : IrTree.Blocks(statement);
      foreach (var deeper in nested.SelectMany(nested => Statements(nested, lambdas)))
        yield return deeper;

      if (statement is IrBlock)
        continue;

      foreach (var node in IrTree.Expressions(statement).SelectMany(Shallow)) {
        var body = node switch { IrBlockValue value => value.Body, IrLambda lambda when lambdas => lambda.Body, _ => null };
        if (body is null)
          continue;

        foreach (var deeper in Statements(body, lambdas))
          yield return deeper;
      }
    }
  }

  /// <summary>Every node of an expression that is no part of the body of a lambda or a block value inside it, those nodes included.</summary>
  private static IEnumerable<IrExpr> Shallow(IrExpr expression) {
    // A stack rather than nested enumerators, as IrTree.Nodes walks: a chain of thousands of operands is no deep recursion.
    var pending = new Stack<IrExpr>();
    pending.Push(expression);
    while (pending.Count > 0) {
      var node = pending.Pop();
      yield return node;
      if (node is IrLambda)
        continue;

      var operands = node is IrBlockValue value ? [value.Value] : IrTree.Operands(node);
      for (var index = operands.Count - 1; index >= 0; --index)
        pending.Push(operands[index]);
    }
  }

  /// <summary>Every expression node of a body, those of its block values and, when asked, its lambdas included.</summary>
  private static IEnumerable<IrExpr> Nodes(IrBlock body, bool lambdas = true) => Statements(body, lambdas).SelectMany(statement => IrTree.Expressions(statement).SelectMany(Shallow));

  /// <summary>The variables a body writes other than by declaring or assigning them, and those its lambdas capture.</summary>
  private static HashSet<IrLocal> Pinned(IrBlock body) {
    var pinned = new HashSet<IrLocal>();
    foreach (var statement in Statements(body))
      switch (statement) {
        case IrForEachSequence loop:
          pinned.Add(loop.Element);
          break;
        case IrForEachCollection { Element: var element, Value: var value }:
          if (element is not null)
            pinned.Add(element);
          if (value is not null)
            pinned.Add(value);
          break;
        case IrUsing scope:
          pinned.Add(scope.Resource);
          break;
        case IrFor loop:
          // A variable of each iteration is bound anew, which the loop names.
          pinned.UnionWith(loop.PerIteration);
          break;
      }

    foreach (var node in Nodes(body))
      switch (node) {
        case IrStep { Target: IrLocalRef stepped }:
          pinned.Add(stepped.Local);
          break;
        case IrBind bind:
          pinned.Add(bind.Local);
          break;
        case IrRef { Place: IrLocalRef referenced }:
          pinned.Add(referenced.Local);
          break;
        case IrIntrinsic intrinsic when IrPointers.IsPointerOperation(intrinsic.Op):
          // An address taken, a pin: the variable itself is the operand, not its value.
          pinned.UnionWith(intrinsic.Arguments.OfType<IrLocalRef>().Select(reference => reference.Local));
          break;
        case IrLambda lambda:
          pinned.UnionWith(lambda.Captures);
          break;
      }

    return pinned;
  }

  /// <summary>
  /// The intervals of the integer variables of a function that only constants and the steps of their
  /// loops write: a write of a constant is a value; a step <c>i = i + c</c> or <c>i++</c> (or the same
  /// down) that ends the body of a <see cref="IrWhile"/> or is the step of a <see cref="IrFor"/>, whose
  /// condition bounds the variable, and which is the only write of it in that loop, takes the bound plus
  /// the step at most (or the bound minus it at least). Steps of both directions, a step that may wrap
  /// and any other write leave a variable its type's interval, as does a variable whose place a body
  /// takes or a lambda captures.
  /// </summary>
  private static Dictionary<IrLocal, (BigInteger, BigInteger)> Counters(IrFunction function) {
    var statements = Statements(function.Body).ToList();
    var nodes = Nodes(function.Body).ToList();
    var placed = new HashSet<IrLocal>();
    foreach (var statement in statements)
      switch (statement) {
        case IrForEachSequence loop:
          placed.Add(loop.Element);
          break;
        case IrForEachCollection { Element: var element, Value: var value }:
          placed.UnionWith(new[] { element, value }.OfType<IrLocal>());
          break;
        case IrUsing scope:
          placed.Add(scope.Resource);
          break;
      }

    foreach (var node in nodes)
      switch (node) {
        case IrBind bind:
          placed.Add(bind.Local);
          break;
        case IrRef { Place: IrLocalRef referenced }:
          placed.Add(referenced.Local);
          break;
        case IrIntrinsic intrinsic when IrPointers.IsPointerOperation(intrinsic.Op):
          placed.UnionWith(intrinsic.Arguments.OfType<IrLocalRef>().Select(reference => reference.Local));
          break;
        case IrLambda lambda:
          placed.UnionWith(lambda.Captures);
          break;
      }

    var counters = new Dictionary<IrLocal, (BigInteger, BigInteger)>();
    foreach (var local in function.Locals.Where(local => local.Type.IsInteger && !local.IsReference && !placed.Contains(local)).Distinct())
      if (Counter(local, statements, nodes) is { } range)
        counters[local] = range;

    return counters;
  }

  /// <summary>The interval of one integer variable written only by constants and the steps of its loops; <see langword="null"/> for any other.</summary>
  private static (BigInteger, BigInteger)? Counter(IrLocal local, List<IrStmt> statements, List<IrExpr> nodes) {
    var (least, most) = Of(local.Type);
    var values = new List<BigInteger>();
    var steps = new List<IrStmt>();
    foreach (var statement in statements)
      switch (statement) {
        case IrDeclare declaration when declaration.Local == local:
          if (declaration.Initializer is not IrConst constant)
            return null;
          values.Add(Value(constant));
          break;
        case IrAssign assignment when assignment.Local == local:
          if (assignment.Value is IrConst written)
            values.Add(Value(written));
          else if (Step(assignment, local) is not null)
            steps.Add(assignment);
          else
            return null;
          break;
        case IrExprStmt { Expression: IrStep { Target: IrLocalRef stepped } } stepping when stepped.Local == local:
          steps.Add(stepping);
          break;
      }

    // A step anywhere else - inside an expression, say - writes it as well.
    if (values.Count == 0 || nodes.OfType<IrStep>().Count(step => step.Target is IrLocalRef stepped && stepped.Local == local) != steps.Count(step => step is IrExprStmt))
      return null;

    var (low, high) = (values.Min(), values.Max());
    var directions = new HashSet<int>();
    foreach (var step in steps) {
      var by = Step(step, local)!.Value;
      directions.Add(by.Sign);
      if (Bound(step, local, statements) is not var (bound, inclusive))
        return null;

      // The value tested last, which the step changes: below the bound going up, above it going down.
      var last = by > 0 ? (inclusive ? bound.High : bound.High - 1) : (inclusive ? bound.Low : bound.Low + 1);
      var next = last + by;
      if (next < least || next > most)
        return null;

      (low, high) = (BigInteger.Min(low, next), BigInteger.Max(high, next));
    }

    return directions.Count > 1 ? null : (low, high);
  }

  /// <summary>The value of an integer constant, an unsigned 64-bit one read as unsigned.</summary>
  private static BigInteger Value(IrConst constant) => constant.Type.IsSigned || constant.Type.Bits < 64 ? new BigInteger(constant.Value) : new BigInteger((ulong)constant.Value);

  /// <summary>The amount a statement steps a variable by: <c>i = i + c</c>, <c>i = c + i</c>, <c>i = i - c</c> or <c>i++</c>, <c>i--</c>; <see langword="null"/> for any other.</summary>
  private static BigInteger? Step(IrStmt statement, IrLocal local) {
    static bool Of(IrExpr expression, IrLocal local) => expression is IrLocalRef reference && reference.Local == local;
    return statement switch {
      IrExprStmt { Expression: IrStep step } => step.Increment ? 1 : -1,
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked, Right: IrConst { Value: > 0 } by } sum } when Of(sum.Left, local) => by.Value,
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.AddChecked, Left: IrConst { Value: > 0 } by } sum } when Of(sum.Right, local) => by.Value,
      IrAssign { Value: IrBinary { Op: IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked, Right: IrConst { Value: > 0 } by } difference } when Of(difference.Left, local) => -by.Value,
      _ => null
    };
  }

  /// <summary>
  /// The bound of the loop a step is the step of - the last statement of the body of a while, or a
  /// statement of the step of a for - when its condition compares the variable with it and the step is
  /// the loop's only write of the variable: the bound's interval and whether the variable may equal it.
  /// </summary>
  private static ((BigInteger Low, BigInteger High) Bound, bool Inclusive)? Bound(IrStmt step, IrLocal local, List<IrStmt> statements) {
    var (condition, inside) = statements.Select(statement => statement switch {
      IrWhile loop when loop.Body.Statements.Count > 0 && ReferenceEquals(loop.Body.Statements[^1], step) => (loop.Condition, (IReadOnlyList<IrBlock>)[loop.Body]),
      IrFor loop when loop.Step.Statements.Any(stepped => ReferenceEquals(stepped, step)) => (loop.Condition, [loop.Body, loop.Step]),
      _ => default((IrExpr, IReadOnlyList<IrBlock>)?)
    }).FirstOrDefault(found => found is not null) ?? default;
    if (condition is not IrBinary comparison)
      return null;

    var writes = inside.SelectMany(block => Statements(block)).Count(statement => statement is IrDeclare declaration && declaration.Local == local
      || statement is IrAssign assignment && assignment.Local == local)
      + inside.SelectMany(block => Nodes(block)).Count(node => node is IrStep { Target: IrLocalRef stepped } && stepped.Local == local);
    if (writes != 1)
      return null;

    // local OP e, or e OP local turned round.
    var (op, other) = comparison.Left is IrLocalRef left && left.Local == local ? (comparison.Op, comparison.Right)
      : comparison.Right is IrLocalRef right && right.Local == local ? (comparison.Op switch {
        IrBinaryOp.Less => IrBinaryOp.Greater,
        IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
        IrBinaryOp.Greater => IrBinaryOp.Less,
        IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
        var same => same
      }, comparison.Left) : (IrBinaryOp.Equal, comparison.Right);
    if (other.Type != local.Type)
      return null;

    var bound = other switch {
      IrConst constant => (Value(constant), Value(constant)),
      _ => Of(other.Type)
    };
    var by = Step(step, local)!.Value;
    return (op, by > 0) switch {
      (IrBinaryOp.Less, true) => (bound, false),
      (IrBinaryOp.LessOrEqual, true) => (bound, true),
      (IrBinaryOp.Greater, false) => (bound, false),
      (IrBinaryOp.GreaterOrEqual, false) => (bound, true),
      _ => null
    };
  }

  /// <summary>The copy of a function, the indices of its float parameters among the arguments of a call, and whether the function is a method with a receiver its calls pass.</summary>
  /// <param name="Function">The copy.</param>
  /// <param name="Parameters">The indices of its integer parameters among the arguments of a call.</param>
  /// <param name="Loose">Whether its result may stand for a negative zero, which only a call where the sign of a zero is unseen may take.</param>
  private sealed record Copy(IrFunction Function, IReadOnlyList<int> Parameters, bool Loose);

  /// <summary>One lowering of a module, with the intervals proven of the variables and results it made integers.</summary>
  private sealed class Lowering(IrType integer, IReadOnlySet<string>? allowed) {

    /// <summary>The functions whose copies a variable passed to a call of them was kept an integer for.</summary>
    public HashSet<string> Relied { get; } = new(StringComparer.Ordinal);

    /// <summary>The functions that gained an integer copy.</summary>
    public HashSet<string> Gained { get; } = new(StringComparer.Ordinal);

    /// <summary>The functions of the module: those a call of which may gain a copy.</summary>
    private HashSet<string> _functions = new(StringComparer.Ordinal);

    /// <summary>The proven intervals of the integer variables of the webs, by function.</summary>
    private readonly Dictionary<string, Dictionary<IrLocal, (BigInteger, BigInteger)>> _variables = new(StringComparer.Ordinal);

    /// <summary>The proven intervals of the results of the copies.</summary>
    private readonly Dictionary<string, (BigInteger, BigInteger)> _results = new(StringComparer.Ordinal);

    /// <summary>The integer variables of the webs, by function, that stand for floats which may be a negative zero.</summary>
    private readonly Dictionary<string, HashSet<IrLocal>> _signed = new(StringComparer.Ordinal);

    /// <summary>The copies whose results may stand for a negative zero.</summary>
    private readonly HashSet<string> _loose = new(StringComparer.Ordinal);

    /// <summary>The intervals of the counters of the loops of the module's functions, by function.</summary>
    private readonly Dictionary<string, Dictionary<IrLocal, (BigInteger, BigInteger)>> _counters = new(StringComparer.Ordinal);

    public IrModule Module(IrModule module) {
      this._functions = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var function in module.Functions)
        this._counters[function.Name] = Counters(function);

      var webbed = this.Variables(module);
      var called = this.Calls(webbed);
      if (!ReferenceEquals(called, webbed))
        webbed = this.Variables(called);

      var changed = !ReferenceEquals(webbed, module);
      var functions = webbed.Functions.Select(function => {
        var body = new Trees(integer, this.Known(function.Name, static _ => null)).Block(function.Body);
        if (ReferenceEquals(body, function.Body))
          return function;

        changed = true;
        return function with { Body = body };
      }).ToList();
      return changed ? webbed with { Functions = functions } : module;
    }

    /// <summary>What the lowering knows of the leaves of a function: its integer variables of the webs, the results of the copies, and the float variables a web being settled gives.</summary>
    private Func<IrExpr, (BigInteger, BigInteger)?> Known(string function, Func<IrLocal, (BigInteger, BigInteger)?> pending) {
      var variables = this._variables.GetValueOrDefault(function);
      var counters = this._counters.GetValueOrDefault(function);
      return leaf => leaf switch {
        IrLocalRef { Type.Kind: IrTypeKind.F64 } reference => pending(reference.Local),
        IrLocalRef reference when variables is not null && variables.TryGetValue(reference.Local, out var range) => range,
        IrLocalRef reference when counters is not null && counters.TryGetValue(reference.Local, out var counted) => counted,
        IrCall call when this._results.TryGetValue(call.Function, out var range) => range,
        _ => null
      };
    }

    /// <summary>Whether a leaf of a function may stand for a negative zero, the float variables of a web being settled as a lookup says.</summary>
    private Func<IrExpr, bool> Signed(string function, Func<IrLocal, bool> pending) {
      var signed = this._signed.GetValueOrDefault(function);
      return leaf => leaf switch {
        IrLocalRef { Type.Kind: IrTypeKind.F64 } reference => pending(reference.Local),
        IrLocalRef reference => signed is not null && signed.Contains(reference.Local),
        // A copy whose result may be a negative zero is called only where the sign is unseen, which the value of no variable is.
        _ => false
      };
    }

    private HashSet<IrLocal> SignedOf(string function) {
      if (!this._signed.TryGetValue(function, out var signed))
        this._signed[function] = signed = [];
      return signed;
    }

    /// <summary>The integer type a web of an interval is stored in.</summary>
    private IrType Storage((BigInteger Low, BigInteger High) range) => integer == IrType.BigInt ? IrType.BigInt : Inside(range, IrType.I32) ? IrType.I32 : IrType.I64;

    // ---- The webs of variables ------------------------------------------------------------------

    private IrModule Variables(IrModule module) {
      var changed = false;
      var functions = module.Functions.Select(function => {
        var narrowed = this.Variables(function);
        changed |= !ReferenceEquals(narrowed, function);
        return narrowed;
      }).ToList();
      return changed ? module with { Functions = functions } : module;
    }

    /// <summary>A function with the float variables of its webs made integers; the function itself when none is.</summary>
    private IrFunction Variables(IrFunction function) {
      var values = new Dictionary<IrLocal, List<IrExpr>>();
      foreach (var statement in Statements(function.Body))
        switch (statement) {
          case IrDeclare { Local: { Type.Kind: IrTypeKind.F64, IsReference: false } local } declaration:
            Values(local).Add(declaration.Initializer ?? new IrConst(IrType.F64, 0));
            break;
          case IrAssign { Local.Type.Kind: IrTypeKind.F64 } assignment:
            Values(assignment.Local).Add(assignment.Value);
            break;
        }

      var pinned = Pinned(function.Body);
      var web = values.Keys.Where(local => !pinned.Contains(local) && function.Locals.Contains(local)).ToHashSet();
      var (ranges, zeros) = this.Settle(function, web, values);
      if (ranges.Count == 0)
        return function;

      var retyped = this.Retyped(function, ranges);
      var proven = this.Proven(function.Name);
      foreach (var (local, range) in ranges)
        proven[retyped[local]] = range;
      this.SignedOf(function.Name).UnionWith(zeros.Select(local => retyped[local]));

      return function with {
        Locals = [.. function.Locals.Select(local => retyped.GetValueOrDefault(local, local))],
        Body = new Retyping(retyped, integer).Block(function.Body)
      };

      List<IrExpr> Values(IrLocal local) {
        if (!values.TryGetValue(local, out var list))
          values[local] = list = [];
        return list;
      }
    }

    /// <summary>
    /// The integer variable of each float variable of a web: of its own name, or, where the function has that variable already
    /// - the counter <c>i</c> beside the index <c>i = 2 * x</c> of Keccak (#3344) - of the first name with a number from 2 up
    /// that no variable of the function has.
    /// </summary>
    private Dictionary<IrLocal, IrLocal> Retyped(IrFunction function, Dictionary<IrLocal, (BigInteger Low, BigInteger High)> ranges) {
      var variables = function.Locals.Concat(function.Parameters).ToHashSet();
      var names = variables.Select(local => local.Name).ToHashSet();
      var retyped = new Dictionary<IrLocal, IrLocal>();
      foreach (var (local, range) in ranges) {
        var narrowed = new IrLocal(local.Name, this.Storage(range));
        retyped[local] = variables.Contains(narrowed) ? new IrLocal(Unique(local.Name, names), narrowed.Type) : narrowed;
        names.Add(retyped[local].Name);
      }

      return retyped;
    }

    private Dictionary<IrLocal, (BigInteger, BigInteger)> Proven(string function) {
      if (!this._variables.TryGetValue(function, out var proven))
        this._variables[function] = proven = [];
      return proven;
    }

    /// <summary>
    /// The intervals of the variables of a web, each the union of its values' given the others', and the
    /// variables that may hold a negative zero: a variable whose value is no integral tree, which still
    /// grows after <see cref="Rounds"/> rounds, or which is read where no integral tree takes it - as a float,
    /// where the sign of a zero is seen too - leaves the web, and the rest settle again. One whose integer
    /// the function has already stays and takes another name (#3344).
    /// </summary>
    private (Dictionary<IrLocal, (BigInteger Low, BigInteger High)>, HashSet<IrLocal>) Settle(IrFunction function, HashSet<IrLocal> web, Dictionary<IrLocal, List<IrExpr>> values) {
      while (web.Count > 0) {
        var ranges = new Dictionary<IrLocal, (BigInteger Low, BigInteger High)>();
        var zeros = new HashSet<IrLocal>();
        var known = this.Known(function.Name, local => web.Contains(local) ? ranges.TryGetValue(local, out var range) ? range : (BigInteger.Zero, BigInteger.Zero) : null);
        var signed = this.Signed(function.Name, zeros.Contains);
        var leaving = new HashSet<IrLocal>();
        for (var round = 0; round <= Rounds && leaving.Count == 0; ++round) {
          var growing = new HashSet<IrLocal>();
          foreach (var local in web)
            foreach (var value in values[local]) {
              if (Range(value, known) is not { } range) {
                leaving.Add(local);
                break;
              }

              if (!zeros.Contains(local) && NegativeZero(value, known, signed)) {
                zeros.Add(local);
                growing.Add(local);
              }

              var before = ranges.TryGetValue(local, out var seen) ? seen : ((BigInteger, BigInteger)?)null;
              var after = before is { } grown ? Union(grown, range)!.Value : range;
              if (before == after)
                continue;

              ranges[local] = after;
              growing.Add(local);
            }

          if (leaving.Count > 0)
            break;

          if (growing.Count == 0) {
            // A variable read where the float itself is needed gains nothing and loses a conversion per read, and the sign of a zero may be seen there.
            var passed = new HashSet<IrLocal>();
            leaving.UnionWith(Exposed(function.Body, web, false, web, value => Range(value, known) is not null, passed,
              callee => this._functions.Contains(callee) && (allowed?.Contains(callee) ?? true), this.Relied));
            // Passed to a call, a variable that may be a negative zero would pass the float of its integer, which is +0.
            leaving.UnionWith(passed.Where(zeros.Contains));
            if (leaving.Count == 0)
              return (ranges, zeros);
          } else if (round == Rounds) {
            leaving.UnionWith(growing);
          }
        }

        web.ExceptWith(leaving);
      }

      return ([], []);
    }

    // ---- The calls ------------------------------------------------------------------------------

    /// <summary>The module with a copy taking and returning integers of each function the calls can call so, and with those calls calling the copy.</summary>
    private IrModule Calls(IrModule module) {
      var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).GroupBy(method => method.Function).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
      var receivers = module.Functions.Where(function => members.TryGetValue(function.Name, out var method) && !method.IsStatic)
        .ToDictionary(function => function.Name, function => function.Parameters[0], StringComparer.Ordinal);
      var copies = new Dictionary<string, Copy>(StringComparer.Ordinal);
      var names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        if (Candidate(function, members, module) is not { } parameters)
          continue;

        var ranges = new Dictionary<int, (BigInteger, BigInteger)>();
        var zeros = new HashSet<int>();
        var proven = 0;
        foreach (var caller in module.Functions.Where(caller => caller.Name != function.Name)) {
          var known = this.Known(caller.Name, static _ => null);
          var signed = this.Signed(caller.Name, static _ => false);
          // A call inside a lambda stays: what is known of the caller's variables is not known of the lambda's.
          foreach (var site in Nodes(caller.Body, false).Where(node => Site(node, function.Name, receivers.GetValueOrDefault(caller.Name)) is not null)) {
            if (Given(site, parameters, known) is not { } given)
              continue;

            ++proven;
            foreach (var (index, range) in given)
              ranges[index] = ranges.TryGetValue(index, out var before) ? Union(before, range)!.Value : range;
            var arguments = site is IrCall direct ? direct.Arguments : ((IrMethodCall)site).Arguments;
            zeros.UnionWith(parameters.Where(index => NegativeZero(arguments[index], known, signed)));
          }
        }

        if (proven == 0)
          continue;

        var name = Unique($"{function.Name}$integral", names);
        if (this.Copied(function, name, parameters, ranges, zeros, receivers.ContainsKey(function.Name)) is not { } copy)
          continue;

        names.Add(name);
        copies[function.Name] = new Copy(copy, parameters, this._loose.Contains(name));
        this.Gained.Add(function.Name);
      }

      if (copies.Count == 0)
        return module;

      var functions = new List<IrFunction>();
      foreach (var function in module.Functions) {
        var calling = new Calling(this, copies, receivers.GetValueOrDefault(function.Name), this.Known(function.Name, static _ => null));
        functions.Add(function with { Body = calling.Block(function.Body) });
        if (copies.TryGetValue(function.Name, out var copy))
          functions.Add(copy.Function);
      }

      return module with { Functions = functions };
    }

    private static string Unique(string name, HashSet<string> names) {
      var unique = name;
      for (var number = 2; names.Contains(unique); ++number)
        unique = $"{name}{number}";
      return unique;
    }

    /// <summary>
    /// The indices among the arguments of a call of the float parameters of a function returning a float
    /// that its body neither writes nor captures; <see langword="null"/> for a function that has none, names
    /// itself, is a virtual method or an accessor, reads its receiver or is named otherwise than by a direct call.
    /// </summary>
    private static List<int>? Candidate(IrFunction function, IReadOnlyDictionary<string, IrMethod> members, IrModule module) {
      if (function.ReturnType != IrType.F64)
        return null;

      var method = members.GetValueOrDefault(function.Name);
      if (method is { IsVirtual: true } or { Kind: not IrMethodKind.Method })
        return null;

      var receives = method is { IsStatic: false };
      var nodes = Nodes(function.Body).ToList();
      if (receives && nodes.Any(node => node is IrLocalRef reference && reference.Local == function.Parameters[0]))
        return null;

      if (nodes.Any(node => Referenced(node) == function.Name))
        return null;

      var written = Pinned(function.Body);
      written.UnionWith(Statements(function.Body).OfType<IrAssign>().Select(assignment => assignment.Local));
      var offset = receives ? 1 : 0;
      var parameters = function.Parameters.Skip(offset).Select((parameter, index) => (parameter, index))
        .Where(pair => pair.parameter is { Type.Kind: IrTypeKind.F64, IsReference: false } && !written.Contains(pair.parameter)).Select(pair => pair.index).ToList();
      if (parameters.Count == 0)
        return null;

      // Named otherwise than by a direct call - a reference to it, a bound method, a virtual call - not every caller is known.
      var named = module.Functions.SelectMany(caller => Nodes(caller.Body))
        .Any(node => Referenced(node) == function.Name && node is not (IrCall or IrMethodCall { Kind: IrMethodCallKind.Direct }));
      return named ? null : parameters;
    }

    /// <summary>The function a node calls or names; <see langword="null"/> for a node that names none.</summary>
    private static string? Referenced(IrExpr node) => node switch {
      IrCall call => call.Function,
      IrMethodCall call => call.Method.Function,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>The arguments of a call of a function the copy can take - for a method, one on the caller's own receiver, which has no effect - without the receiver; <see langword="null"/> for any other node.</summary>
    public static IReadOnlyList<IrExpr>? Site(IrExpr node, string function, IrLocal? receiver) => node switch {
      IrCall call when call.Function == function => call.Arguments,
      IrMethodCall { Kind: IrMethodCallKind.Direct, Target: null } call when call.Method.Function == function => call.Arguments,
      IrMethodCall { Kind: IrMethodCallKind.Direct, Target: IrLocalRef target } call when call.Method.Function == function && receiver is not null && target.Local == receiver => call.Arguments,
      _ => null
    };

    /// <summary>The intervals of the float arguments of a call, every one an integral tree; <see langword="null"/> otherwise.</summary>
    public static Dictionary<int, (BigInteger, BigInteger)>? Given(IrExpr site, IReadOnlyList<int> parameters, Func<IrExpr, (BigInteger, BigInteger)?> known) {
      var arguments = site is IrCall call ? call.Arguments : ((IrMethodCall)site).Arguments;
      var given = new Dictionary<int, (BigInteger, BigInteger)>();
      foreach (var index in parameters) {
        if (Range(arguments[index], known) is not { } range)
          return null;
        given[index] = range;
      }

      return given;
    }

    /// <summary>The copy of a function with its float parameters integers and its result one; <see langword="null"/> where a result is no integral tree.</summary>
    private IrFunction? Copied(IrFunction function, string name, IReadOnlyList<int> parameters, Dictionary<int, (BigInteger, BigInteger)> ranges, HashSet<int> zeros, bool receives) {
      var offset = receives ? 1 : 0;
      var retyped = parameters.ToDictionary(index => function.Parameters[index + offset], index => new IrLocal(function.Parameters[index + offset].Name, this.Storage(ranges[index])));
      if (retyped.Values.Any(local => function.Locals.Contains(local) || function.Parameters.Contains(local)))
        return null;

      var body = new Retyping(retyped, integer).Block(function.Body);
      // A parameter that may stand for a negative zero is read only where its sign is unseen, the results' callers included.
      var signs = zeros.Select(index => retyped[function.Parameters[index + offset]]).ToHashSet();
      if (Exposed(body, signs, true).Count > 0)
        return null;

      var copy = new IrFunction(name, false, IrType.F64, [.. function.Parameters.Skip(offset).Select(parameter => retyped.GetValueOrDefault(parameter, parameter))], function.Locals, body);
      var proven = this.Proven(name);
      foreach (var index in parameters)
        proven[retyped[function.Parameters[index + offset]]] = ranges[index];
      this.SignedOf(name).UnionWith(signs);

      copy = this.Variables(copy);
      // A result inside a block value is none the rewriting reaches; one of a lambda is the lambda's.
      var results = IrBodies.Statements(copy.Body).OfType<IrReturn>().ToList();
      var known = this.Known(name, static _ => null);
      (BigInteger, BigInteger)? result = null;
      // The function returns a float, so every result has a value.
      foreach (var value in results.Select(statement => statement.Value!)) {
        if (Range(value, known) is not { } range) {
          result = null;
          break;
        }

        result = result is { } before ? Union(before, range) : range;
      }

      if (result is not { } returned || Statements(copy.Body, false).OfType<IrReturn>().Count() != results.Count) {
        this._variables.Remove(name);
        this._signed.Remove(name);
        return null;
      }

      var type = this.Storage(returned);
      this._results[name] = returned;
      var signed = this.Signed(name, static _ => false);
      if (results.Any(statement => NegativeZero(statement.Value!, known, signed)))
        this._loose.Add(name);
      return copy with { ReturnType = type, Body = this.Returning(copy.Body, type) };
    }

    /// <summary>A body whose float results are integers, each returned as one.</summary>
    private IrBlock Returning(IrBlock block, IrType type) => block with { Statements = [.. block.Statements.Select(statement => this.Returning(statement, type))] };

    private IrStmt Returning(IrStmt statement, IrType type) => statement switch {
      IrBlock nested => this.Returning(nested, type),
      IrReturn { Value: { } value } => new IrReturn(Narrowed(value, type, integer)),
      _ => IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(block => this.Returning(block, type))]) : statement
    };

    /// <summary>The rewriting of the calls a copy can take: the copy is called with integers, its result made a float.</summary>
    private sealed class Calling(Lowering lowering, IReadOnlyDictionary<string, Copy> copies, IrLocal? receiver, Func<IrExpr, (BigInteger, BigInteger)?> known) {

      public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

      private IrStmt Statement(IrStmt statement) {
        if (statement is IrBlock nested)
          return this.Block(nested);

        var hidden = Hidden(statement, false);
        return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => this.Expression(expression, hidden))], [.. IrTree.Blocks(statement).Select(this.Block)]);
      }

      private IrExpr Expression(IrExpr expression, bool hidden) {
        switch (expression) {
          case IrLambda:
            return expression;
          case IrBlockValue value:
            return value with { Body = this.Block(value.Body), Value = this.Expression(value.Value, hidden) };
        }

        // Whether the call is proven is decided on its arguments as they were, which gave the copy's intervals.
        var copy = this.Called(expression);
        if (copy is { Loose: true } && !hidden)
          copy = null;

        var operands = IrTree.Operands(expression);
        var flags = Hidden(expression, hidden);
        var rewritten = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select((operand, index) => this.Expression(operand, flags[index]))]);
        if (copy is null)
          return rewritten;

        var arguments = rewritten is IrCall direct ? direct.Arguments : ((IrMethodCall)rewritten).Arguments;
        var types = copy.Function.Parameters;
        var passed = arguments.Select((argument, index) => copy.Parameters.Contains(index) ? Narrowed(argument, types[index].Type, lowering.Integer) : argument).ToList();
        return new IrConvert(IrType.F64, new IrCall(copy.Function.Name, copy.Function.ReturnType, passed) { Origins = expression.Origins });
      }

      private Copy? Called(IrExpr expression) {
        var function = expression switch { IrCall call => call.Function, IrMethodCall call => call.Method.Function, _ => null };
        if (function is null || !copies.TryGetValue(function, out var copy) || Site(expression, function, receiver) is null)
          return null;

        return Given(expression, copy.Parameters, known) is null ? null : copy;
      }

    }

    /// <summary>The integer type the trees are computed in.</summary>
    public IrType Integer => integer;

  }

  /// <summary>An integral tree whose interval the type holds as a value of the type: an integer leaf as itself, any other tree computed in the integers of the trees.</summary>
  private static IrExpr Narrowed(IrExpr expression, IrType type, IrType integer) {
    switch (expression) {
      case IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true } or { IsBigInt: true } } leaf }:
        return leaf.Type == type ? leaf : new IrConvert(type, leaf);
      case IrConst constant:
        var value = BitConverter.Int64BitsToDouble(constant.Value);
        return type == IrType.BigInt ? new IrBigConst(new BigInteger(value)) : new IrConst(type, (long)value);
    }

    var tree = Trees.Integer(expression, integer, static leaf => leaf);
    return tree.Type == type ? tree : new IrConvert(type, tree);
  }

  /// <summary>The rewriting of a body whose float variables of a web are integers now: each read an integer made a float, each write the integer of its tree.</summary>
  private sealed class Retyping(IReadOnlyDictionary<IrLocal, IrLocal> retyped, IrType integer) {

    public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) {
      switch (statement) {
        case IrBlock nested:
          return this.Block(nested);
        case IrDeclare declaration when retyped.TryGetValue(declaration.Local, out var local):
          return new IrDeclare(local, declaration.Initializer is { } initializer ? Narrowed(this.Expression(initializer), local.Type, integer) : null);
        case IrAssign assignment when retyped.TryGetValue(assignment.Local, out var local):
          return new IrAssign(local, Narrowed(this.Expression(assignment.Value), local.Type, integer));
      }

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);
    }

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference when retyped.TryGetValue(reference.Local, out var local):
          return new IrConvert(IrType.F64, new IrLocalRef(local) { Origins = reference.Origins });
        case IrLambda:
          // A captured variable is no member of a web; a lambda's own variables are its own.
          return expression;
        case IrBlockValue value:
          return value with { Body = this.Block(value.Body), Value = this.Expression(value.Value) };
      }

      var operands = IrTree.Operands(expression);
      return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
    }

  }

  /// <summary>The rewriting of the trees of a function, from the outside in, given what is known of its leaves.</summary>
  private sealed class Trees(IrType integer, Func<IrExpr, (BigInteger, BigInteger)?> known) {

    /// <summary>
    /// The contract of a conversion of an integer the type holds, under which it converts alike: a wrap
    /// of a machine integer costs nothing, a bigint's costs a mask, its check one comparison.
    /// </summary>
    private IrConversion Held => integer == IrType.BigInt ? IrConversion.Trap : IrConversion.Wrap;

    public IrBlock Block(IrBlock block) {
      var statements = block.Statements.Select(this.Statement).ToList();
      return statements.Zip(block.Statements).All(pair => ReferenceEquals(pair.First, pair.Second)) ? block : block with { Statements = statements };
    }

    private IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock nested)
        return this.Block(nested);

      var expressions = IrTree.Expressions(statement).ToList();
      var blocks = IrTree.Blocks(statement).ToList();
      var mapped = expressions.Select(this.Expression).ToList();
      var inner = blocks.Select(this.Block).ToList();
      if (mapped.Zip(expressions).All(pair => ReferenceEquals(pair.First, pair.Second)) && inner.Zip(blocks).All(pair => ReferenceEquals(pair.First, pair.Second)))
        return statement;

      return IrTree.With(statement, mapped, inner);
    }

    public IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrConvert { Type.IsInteger: true, Operand: IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true } or { IsBigInt: true } } leaf } } conversion
          when conversion.Type != IrType.BigInt && (known(leaf) ?? Of32(leaf.Type)) is { } held && Inside(held, conversion.Type):
          // An integer made a float and back: the float held it exactly, and the type holds it.
          var value = this.Expression(leaf);
          return value.Type == conversion.Type ? value : new IrConvert(conversion.Type, value);
        case IrConvert { Type.IsInteger: true, Operand: { Type.Kind: IrTypeKind.F64 } operand } conversion
          when conversion.Type != IrType.BigInt && Node(operand) && Range(operand, known) is { } range
            && (Inside(range, conversion.Type) || conversion.Contract != IrConversion.Saturate):
          // A value the type holds converts alike under every contract; a saturation of one it does not stays a float's.
          return conversion with { Operand = Integer(operand, integer, this.Expression), Contract = Inside(range, conversion.Type) ? this.Held : conversion.Contract };
        case IrBinary {
          Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual,
          Left.Type.Kind: IrTypeKind.F64, Right.Type.Kind: IrTypeKind.F64
        } comparison
          when (Node(comparison.Left) || Node(comparison.Right) || (Leaf(comparison.Left) && Leaf(comparison.Right)))
            && Range(comparison.Left, known) is not null && Range(comparison.Right, known) is not null:
          return comparison with { Left = Integer(comparison.Left, integer, this.Expression), Right = Integer(comparison.Right, integer, this.Expression) };
        case IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [{ Type.Kind: IrTypeKind.F64 } operand] } conversion
          when (Node(operand) || Leaf(operand)) && Range(operand, known) is { } wrapped:
          // ToInt32 of an integer is the integer modulo 2^32: a wrap, which an integer the type holds does not need.
          return new IrConvert(conversion.Type, Integer(operand, integer, this.Expression), Inside(wrapped, conversion.Type) ? this.Held : IrConversion.Wrap) { Origins = conversion.Origins };
        case IrLambda:
          return expression;
      }

      var operands = IrTree.Operands(expression);
      if (operands.Count == 0)
        return expression;

      var mapped = operands.Select(this.Expression).ToList();
      return mapped.Zip(operands).All(pair => ReferenceEquals(pair.First, pair.Second)) ? expression : IrTree.With(expression, mapped);
    }

    /// <summary>Whether an expression is an operation of a tree, not a leaf alone: a leaf converted is no float arithmetic saved.</summary>
    private static bool Node(IrExpr expression) => expression is IrBinary or IrUnary or IrConditional;

    /// <summary>Whether an expression is an integer made a float: two of them compare as the integers do.</summary>
    private static bool Leaf(IrExpr expression) => expression is IrConvert { Operand.Type: { IsInteger: true } or { IsBigInt: true } };

    /// <summary>An integral tree as the same operations on integers of a type, the leaves rewritten as a function says.</summary>
    public static IrExpr Integer(IrExpr expression, IrType integer, Func<IrExpr, IrExpr> leaves) => expression switch {
      IrConvert { Operand: var operand } => operand.Type == integer ? leaves(operand) : new IrConvert(integer, leaves(operand)),
      IrConst constant when integer == IrType.BigInt => new IrBigConst(new BigInteger(BitConverter.Int64BitsToDouble(constant.Value))),
      IrConst constant => new IrConst(integer, (long)BitConverter.Int64BitsToDouble(constant.Value)),
      IrUnary unary => new IrUnary(unary.Op, Integer(unary.Operand, integer, leaves)),
      IrConditional choice => new IrConditional(leaves(choice.Condition), Integer(choice.WhenTrue, integer, leaves), Integer(choice.WhenFalse, integer, leaves)),
      _ => new IrBinary(((IrBinary)expression).Op, Integer(((IrBinary)expression).Left, integer, leaves), Integer(((IrBinary)expression).Right, integer, leaves))
    };

  }

}
