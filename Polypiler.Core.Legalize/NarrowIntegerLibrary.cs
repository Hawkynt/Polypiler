using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Legalize;

/// <summary>
/// The legalization of the integer arithmetic of 32 and 64 bits into limbs of a narrow width, for a
/// profile whose widest native integer is narrower than 32 bits (ADR 0303): every operation on such
/// integers becomes the call of its helper of the runtime library
/// (<c>Polypiler.Core.IR/Helpers/Runtime</c>, the family of <c>AddLimbs32</c>), told the limb width. What
/// stays is what such a profile computes or represents itself: an operation whose integer operands all
/// lie within a byte and whose result does too or is cut back to one by the expression around it, which
/// is one operation on its narrowest integer; a conversion that only drops,
/// fills with zeros or reinterprets limbs; and the limb access <see cref="IrIntrinsicOp.Limb"/> and
/// <see cref="IrIntrinsicOp.WithLimb"/>. A signed widening fills the limbs above the source with its
/// sign through a helper; a checked conversion, an intrinsic and a step use the libraries of the
/// operations, whose own arithmetic is legalized the same way in turn.
/// </summary>
public static class NarrowIntegerLibrary {

  /// <summary>The rewrite for a limb width.</summary>
  /// <param name="width">The limb width in bits: 1, 2, 4 or 8.</param>
  /// <param name="primitives">The operations on integers of 32 and 64 bits the profile computes itself (ADR 0301, the primitives a backend declares).</param>
  /// <returns>The rewrite: a node as the call of its helper, or <see langword="null"/> for one the profile keeps.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The width does not divide 8.</exception>
  public static LibraryRewrite Rewrite(int width, NarrowPrimitives primitives = NarrowPrimitives.None) {
    if (width is not (1 or 2 or 4 or 8))
      throw new ArgumentOutOfRangeException(nameof(width), width, "a limb width divides 8");

    return (expression, calls) => Kept(expression, primitives) ? null : Call(expression, calls, width);
  }

  /// <summary>
  /// The helpers of the limb library a legalized module carries, specialized to the limb width of its
  /// profile: every one is called with that width, so its parameter <c>width</c> becomes the constant
  /// and is dropped, with the argument of every call to the helper, and the mask of the width is that
  /// constant's, the helper <c>LimbMask</c> then dropped. The limb loops then run a fixed number of times and the limb positions are constants,
  /// which folding and unrolling (O0001, O0023) make plain limb accesses of the target's
  /// representation; and a helper's frame holds no word for a width it never reads.
  /// </summary>
  /// <param name="module">A module legalized by <see cref="Rewrite"/> at <paramref name="width"/>.</param>
  /// <param name="width">The limb width the module was legalized at.</param>
  /// <returns>The module, its limb helpers specialized; the module itself where it carries none.</returns>
  public static IrModule Specialize(IrModule module, int width) {
    ArgumentNullException.ThrowIfNull(module);
    if (width is not (1 or 2 or 4 or 8))
      throw new ArgumentOutOfRangeException(nameof(width), width, "a limb width divides 8");

    var helpers = new HashSet<string>(StringComparer.Ordinal);
    string? mask = null;
    foreach (var (function, implementation) in module.Implementations) {
      if (implementation.StartsWith("Limb", StringComparison.Ordinal) || implementation.Contains("Limbs", StringComparison.Ordinal))
        helpers.Add(function);
      if (implementation == "LimbMask")
        mask = function;
    }

    // The position of the width among the parameters of each helper that takes it.
    var dropped = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var function in module.Functions)
      if (helpers.Contains(function.Name) && function.Name != mask) {
        var index = function.Parameters.ToList().FindIndex(local => local.Name == "width" && local.Type == IrType.U8);
        if (index >= 0)
          dropped[function.Name] = index;
      }

    if (dropped.Count == 0 && mask is null)
      return module;

    var constant = new IrConst(IrType.U8, width);
    var ones = new IrConst(IrType.U8, (1 << width) - 1);
    IrExpr Call(IrExpr node) => node switch {
      IrCall call when call.Function == mask => ones,
      IrCall call when dropped.TryGetValue(call.Function, out var index) => call with { Arguments = [.. call.Arguments.Where((_, at) => at != index)] },
      _ => node
    };

    // LimbMask is folded at every call, so the module no longer carries it.
    var functions = new List<IrFunction>(module.Functions.Count);
    foreach (var function in module.Functions) {
      if (function.Name == mask)
        continue;

      var parameter = dropped.TryGetValue(function.Name, out var index) ? function.Parameters[index] : null;
      var body = (IrBlock)Substituted(function.Body, parameter, constant, Call);
      functions.Add(parameter is null
        ? function with { Body = body }
        : function with { Body = body, Parameters = [.. function.Parameters.Where((_, at) => at != index)] });
    }

    return module with {
      Functions = functions,
      Implementations = [.. module.Implementations.Where(pair => pair.Function != mask)]
    };
  }

  private static IrStmt Substituted(IrStmt statement, IrLocal? parameter, IrConst constant, Func<IrExpr, IrExpr> call)
    => statement is IrBlock block
      ? block with { Statements = [.. block.Statements.Select(inner => Substituted(inner, parameter, constant, call))] }
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Substituted(expression, parameter, constant, call))],
      [.. IrTree.Blocks(statement).Select(block => (IrBlock)Substituted(block, parameter, constant, call))]);

  private static IrExpr Substituted(IrExpr expression, IrLocal? parameter, IrConst constant, Func<IrExpr, IrExpr> call)
    => expression is IrLocalRef reference && parameter is not null && ReferenceEquals(reference.Local, parameter)
      ? constant
      : expression is IrLambda lambda
      ? lambda with { Body = (IrBlock)Substituted(lambda.Body, parameter, constant, call) }
      : call(IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => Substituted(operand, parameter, constant, call))]));

  /// <summary>Whether a profile computes a node on integers of 32 or 64 bits itself, by a primitive it declares.</summary>
  private static bool Kept(IrExpr node, NarrowPrimitives primitives)
    => primitives.HasFlag(NarrowPrimitives.Equality) && node switch {
      IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual } binary => binary.Left.Type.IsWideInteger,
      IrGenericEquals equality => equality.Left.Type.IsWideInteger && !equality.Left.Type.IsEnum,
      _ => false
    };

  /// <summary>
  /// A node on integers of 32 or 64 bits as the call of its helper for a limb width;
  /// <see langword="null"/> for a node the profile keeps.
  /// </summary>
  /// <param name="node">The node, its operands legalized.</param>
  /// <param name="calls">Makes the calls.</param>
  /// <param name="width">The limb width in bits.</param>
  /// <returns>An expression of the type of the node that evaluates its operands once, in their order.</returns>
  public static IrExpr? Call(IrExpr node, LibraryCalls calls, int width) {
    ArgumentNullException.ThrowIfNull(node);
    ArgumentNullException.ThrowIfNull(calls);
    return node switch {
      IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder } binary
        when binary.Left.Type.IsWideInteger && !binary.Left.Type.IsEnum && OnBytes(binary, calls.Parent, binary.Left, binary.Right) => Bytes(binary, calls),
      IrBinary binary when binary.Left.Type.IsWideInteger && !binary.Left.Type.IsEnum && !OnBytes(binary, calls.Parent, binary.Left, binary.Right) => Binary(binary, calls, width),
      IrUnary unary when unary.Type.IsWideInteger && !unary.Type.IsEnum && unary.Op != IrUnaryOp.LogicalNot && !OnBytes(unary, calls.Parent, unary.Operand) => Unary(unary, calls, width),
      IrConvert conversion when conversion.Type.IsInteger && conversion.Operand.Type.IsInteger && !conversion.Type.IsEnum && !conversion.Operand.Type.IsEnum
        => Conversion(conversion, calls, width),
      IrStep step when step.Type.IsWideInteger && !step.Type.IsEnum => Step(step, calls, width),
      IrIntrinsic { Op: IrIntrinsicOp.Limb or IrIntrinsicOp.WithLimb } => null,
      IrIntrinsic intrinsic when intrinsic.Arguments.Count > 0 && IntegerLibrary.Operand(intrinsic) is { IsInteger: true } => IntegerLibrary.Call(intrinsic, calls),
      IrGenericEquals equality when equality.Left.Type.IsWideInteger && !equality.Left.Type.IsEnum
        => calls.Legalize(new IrBinary(IrBinaryOp.Equal, equality.Left, equality.Right)),
      IrGenericCompare order when order.Left.Type.IsWideInteger && !order.Left.Type.IsEnum => Order(order, calls, width),
      _ => null
    };
  }

  /// <summary>
  /// The bounds of an integer value as far as its form shows them, or <see langword="null"/> where it
  /// shows none: a constant, a byte or a truth value widened, and the operations on such values.
  /// </summary>
  /// <param name="value">The value.</param>
  /// <returns>The smallest and the largest value it can have.</returns>
  public static (Int128 Low, Int128 High)? Bounds(IrExpr value) {
    ArgumentNullException.ThrowIfNull(value);
    return value switch {
      IrConst constant when constant.Type.IsInteger => (IrOperators.Number(constant.Type, constant.Value), IrOperators.Number(constant.Type, constant.Value)),
      IrConvert { Operand.Type.Representation: var from } when from == IrType.Bool => (0, 1),
      IrConvert conversion when conversion.Operand.Type.IsInteger && conversion.Operand.Type.Bits <= 8 && conversion.Type.Bits > conversion.Operand.Type.Bits
        => (IrOperators.Minimum(conversion.Operand.Type), IrOperators.Maximum(conversion.Operand.Type)),
      IrConvert conversion when conversion.Operand.Type.IsInteger && Bounds(conversion.Operand) is { } inner
        && inner.Low >= IrOperators.Minimum(conversion.Type) && inner.High <= IrOperators.Maximum(conversion.Type) => inner,
      IrBinary binary => Bounds(binary),
      IrConditional conditional when Bounds(conditional.WhenTrue) is { } yes && Bounds(conditional.WhenFalse) is { } no
        => (Int128.Min(yes.Low, no.Low), Int128.Max(yes.High, no.High)),
      _ => null
    };
  }

  /// <summary>
  /// What a legalized module computes beyond a byte: an operation on integers with an operand that may
  /// lie outside a byte, or whose result may leave a byte and is used otherwise than cut back to one; a
  /// step or an intrinsic other than the limb access on an integer of 32 or 64 bits. A module legalized
  /// for a profile of narrow limbs, and the runtime library it carries, has none.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>Each such node in the function it lies in, as text; none for a module that computes on bytes alone.</returns>
  public static IReadOnlyList<string> Wider(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var found = new List<string>();
    foreach (var function in module.Functions)
      Visit(function.Body, function.Name, found);
    return found;
  }

  private static void Visit(IrBlock block, string function, List<string> found) {
    foreach (var statement in block.Statements) {
      foreach (var expression in IrTree.Expressions(statement))
        Visit(expression, null, function, found);
      foreach (var inner in IrTree.Blocks(statement))
        Visit(inner, function, found);
    }
  }

  private static void Visit(IrExpr node, IrExpr? parent, string function, List<string> found) {
    var problem = node switch {
      IrBinary binary when binary.Left.Type.IsInteger && binary.Op is not (IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr) => Computed(binary, parent, binary.Left, binary.Right),
      IrUnary unary when unary.Type.IsInteger && unary.Op != IrUnaryOp.LogicalNot => Computed(unary, parent, unary.Operand),
      IrStep step when step.Type.IsWideInteger => "a step",
      IrIntrinsic { Op: not (IrIntrinsicOp.Limb or IrIntrinsicOp.WithLimb) } intrinsic when intrinsic.Arguments.Count > 0 && IntegerLibrary.Operand(intrinsic).IsWideInteger
        => "the intrinsic " + intrinsic.Op,
      IrLambda lambda => Lambda(lambda, function, found),
      _ => null
    };
    if (problem is not null)
      found.Add($"{function}: {problem}");

    foreach (var operand in IrTree.Operands(node))
      Visit(operand, node, function, found);
  }

  private static string? Lambda(IrLambda lambda, string function, List<string> found) {
    Visit(lambda.Body, function, found);
    return null;
  }

  /// <summary>
  /// The operations on bytes in a body: each operation on integers whose operands lie within a byte and
  /// whose result does, is a truth value, or is cut back to a byte by the conversion it is an operand of.
  /// A profile computes them on the digits of a byte alone, as their result is exact there or cut back.
  /// </summary>
  /// <param name="body">The body, with the lambdas in it.</param>
  /// <returns>The nodes, by reference.</returns>
  public static IReadOnlySet<IrExpr> ByteOperations(IrBlock body) {
    ArgumentNullException.ThrowIfNull(body);
    var found = new HashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    Collect(body, found);
    return found;
  }

  private static void Collect(IrBlock block, HashSet<IrExpr> found) {
    foreach (var statement in block.Statements) {
      foreach (var expression in IrTree.Expressions(statement))
        Collect(expression, null, found);
      foreach (var inner in IrTree.Blocks(statement))
        Collect(inner, found);
    }
  }

  private static void Collect(IrExpr node, IrExpr? parent, HashSet<IrExpr> found) {
    var onBytes = node switch {
      IrBinary binary when binary.Left.Type.IsInteger && binary.Op is not (IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr)
        => OnBytes(binary, parent, binary.Left, binary.Right),
      IrUnary unary when unary.Type.IsInteger && unary.Op != IrUnaryOp.LogicalNot => OnBytes(unary, parent, unary.Operand),
      IrLambda lambda => Collected(lambda.Body, found),
      _ => false
    };
    if (onBytes)
      found.Add(node);

    foreach (var operand in IrTree.Operands(node))
      Collect(operand, node, found);
  }

  private static bool Collected(IrBlock body, HashSet<IrExpr> found) {
    Collect(body, found);
    return false;
  }

  /// <summary>Why an operation computes beyond a byte, or <see langword="null"/>.</summary>
  private static string? Computed(IrExpr node, IrExpr? parent, params IrExpr[] operands) {
    var what = node is IrBinary binary ? binary.Op.ToString() : ((IrUnary)node).Op.ToString();
    if (!InByte(operands))
      return $"{what} on {operands[0].Type} with an operand beyond a byte";

    return CutToByte(node, parent) ? null : $"{what} on {operands[0].Type} with a result beyond a byte that is not cut back to one";
  }

  /// <summary>
  /// Whether an operation is one of the narrowest integer: its operands lie within a byte, and so does
  /// its result, or the expression it is an operand of cuts it back to one.
  /// </summary>
  private static bool OnBytes(IrExpr node, IrExpr? parent, params IrExpr[] operands) => InByte(operands) && CutToByte(node, parent);

  /// <summary>Whether a result is a truth value, lies within a byte, or is cut back to one by a conversion to at most 8 bits.</summary>
  private static bool CutToByte(IrExpr node, IrExpr? parent)
    => !node.Type.IsInteger || InByte(node) || parent is IrConvert { Type: { IsInteger: true, Bits: <= 8 } };

  /// <summary>Whether every operand lies within a byte, so that the operation is one on the narrowest integer.</summary>
  private static bool InByte(params IrExpr[] operands) {
    foreach (var operand in operands)
      if (Bounds(operand) is not { } bounds || bounds.Low < 0 || bounds.High > 255)
        return false;

    return true;
  }

  private static (Int128 Low, Int128 High)? Bounds(IrBinary binary) {
    if (Bounds(binary.Left) is not { } left || Bounds(binary.Right) is not { } right)
      return binary.Op == IrBinaryOp.And && (Bounds(binary.Left) ?? Bounds(binary.Right)) is { } known && known.Low >= 0 ? (0, known.High) : null;

    var natural = left.Low >= 0 && right.Low >= 0;
    return binary.Op switch {
      IrBinaryOp.Add => (left.Low + right.Low, left.High + right.High),
      IrBinaryOp.Subtract => (left.Low - right.High, left.High - right.Low),
      IrBinaryOp.Multiply when natural => (left.Low * right.Low, left.High * right.High),
      IrBinaryOp.And when natural => (0, Int128.Min(left.High, right.High)),
      IrBinaryOp.And when left.Low >= 0 || right.Low >= 0 => (0, left.Low >= 0 ? left.High : right.High),
      IrBinaryOp.Or or IrBinaryOp.Xor when natural => (0, Ones(Int128.Max(left.High, right.High))),
      IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical when natural && right.High < 32 => (left.Low >> (int)right.High, left.High >> (int)right.Low),
      IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical when left.Low >= 0 => (0, left.High),
      IrBinaryOp.ShiftLeft when natural && right.High < 32 => (left.Low << (int)right.Low, left.High << (int)right.High),
      IrBinaryOp.Divide when natural && right.Low > 0 => (left.Low / right.High, left.High / right.Low),
      IrBinaryOp.Remainder when natural => (0, Int128.Min(left.High, Int128.Max(right.High - 1, 0))),
      _ => null
    };
  }

  /// <summary>The smallest number of the form 2^k - 1 that is at least a value.</summary>
  private static Int128 Ones(Int128 value) {
    Int128 ones = 0;
    while (ones < value)
      ones = (ones << 1) | 1;
    return ones;
  }

  /// <summary>The unsigned type of the width of an integer type of 32 or 64 bits, which the helpers take.</summary>
  private static IrType Unsigned(IrType type) => type.IsLong ? IrType.U64 : IrType.U32;

  private static string Suffix(IrType type) => type.IsLong ? "64" : "32";

  private static IrConst Width(int width) => new(IrType.U8, width);

  private static IrConst Truth(bool value) => new(IrType.Bool, value ? 1 : 0);

  /// <summary>The call of a helper on the patterns of its operands, its result of the type of the node.</summary>
  private static IrExpr Helper(LibraryCalls calls, string name, IrType type, int width, params IReadOnlyList<IrExpr> arguments)
    => calls.Call(name + Suffix(arguments[0].Type), type, [.. arguments, Width(width)]);

  private static IrExpr Binary(IrBinary binary, LibraryCalls calls, int width) {
    var (left, right) = (binary.Left, binary.Right);
    var type = left.Type;
    var signed = type.IsSigned;
    var sign = signed ? "Signed" : "Unsigned";
    IrExpr Named(string name) => Helper(calls, name, binary.Type, width, left, right);
    IrExpr Shifted(string name) => calls.Call(name + Suffix(type), type, left, right, Width(width));
    return binary.Op switch {
      IrBinaryOp.Add => Named("AddLimbs"),
      IrBinaryOp.Subtract => Named("SubtractLimbs"),
      IrBinaryOp.Multiply => Named("MultiplyLimbs"),
      IrBinaryOp.And => Named("AndLimbs"),
      IrBinaryOp.Or => Named("OrLimbs"),
      IrBinaryOp.Xor => Named("XorLimbs"),
      // The unsigned quotient and remainder, and the shifts to the right, call the helper that computes
      // them directly rather than the one that names them, which would hold a frame of its own.
      IrBinaryOp.Divide when !signed => calls.Call("DivideLimbs" + Suffix(type), binary.Type, left, right, Truth(false), Width(width)),
      IrBinaryOp.Remainder when !signed => calls.Call("DivideLimbs" + Suffix(type), binary.Type, left, right, Truth(true), Width(width)),
      IrBinaryOp.Divide => Named("Divide" + sign + "Limbs"),
      IrBinaryOp.Remainder => Named("Remainder" + sign + "Limbs"),
      IrBinaryOp.AddChecked => Named("AddChecked" + sign + "Limbs"),
      IrBinaryOp.SubtractChecked => Named("SubtractChecked" + sign + "Limbs"),
      IrBinaryOp.MultiplyChecked => Named("MultiplyChecked" + sign + "Limbs"),
      IrBinaryOp.ShiftLeft => Shifted("ShiftLeftLimbs"),
      IrBinaryOp.ShiftRight => calls.Call("ShiftRightLimbs" + Suffix(type), type, left, right, Truth(signed), Width(width)),
      IrBinaryOp.ShiftRightLogical => calls.Call("ShiftRightLimbs" + Suffix(type), type, left, right, Truth(false), Width(width)),
      _ => Compared(binary.Op, left, right, signed, calls, width)
    };
  }

  /// <summary>
  /// A product, quotient or remainder of two values within a byte, which a profile of narrow limbs does
  /// not compute itself: the low byte of the product shifted in and added (exact where it stays within a
  /// byte, and all a cut back to a byte keeps), the quotient and remainder by the division of bytes. The
  /// operands are not negative, so the signed and the unsigned quotient agree, and two bytes multiplied
  /// never overflow an <c>int</c>.
  /// </summary>
  private static IrExpr Bytes(IrBinary binary, LibraryCalls calls) => binary.Op switch {
    IrBinaryOp.Divide => calls.Call("DivideBytes", binary.Type, binary.Left, binary.Right),
    IrBinaryOp.Remainder => calls.Call("RemainderBytes", binary.Type, binary.Left, binary.Right),
    _ => calls.Call("LimbProductLow", binary.Type, binary.Left, binary.Right, Width(8))
  };

  /// <summary>
  /// A comparison as the order the helper gives, a byte: 0 where the first operand is less, 1 where both
  /// are equal, 2 where it is greater; each relation is a test of that byte.
  /// </summary>
  private static IrExpr Compared(IrBinaryOp op, IrExpr left, IrExpr right, bool signed, LibraryCalls calls, int width) {
    var order = new IrConvert(IrType.I32, calls.Call("CompareLimbs" + Suffix(left.Type), IrType.U8, left, right, Truth(signed), Width(width)));
    var (test, against) = op switch {
      IrBinaryOp.Equal => (IrBinaryOp.Equal, 1),
      IrBinaryOp.NotEqual => (IrBinaryOp.NotEqual, 1),
      IrBinaryOp.Less => (IrBinaryOp.Equal, 0),
      IrBinaryOp.LessOrEqual => (IrBinaryOp.NotEqual, 2),
      IrBinaryOp.Greater => (IrBinaryOp.Equal, 2),
      IrBinaryOp.GreaterOrEqual => (IrBinaryOp.NotEqual, 0),
      _ => throw new ArgumentOutOfRangeException(nameof(op), op, "no operator on integers")
    };
    return new IrBinary(test, order, new IrConst(IrType.I32, against));
  }

  /// <summary>The order of a generic comparison, -1, 0 or 1, from the helper that chooses it by the order of the limbs.</summary>
  private static IrExpr Order(IrGenericCompare order, LibraryCalls calls, int width)
    => calls.Call("OrderLimbs" + Suffix(order.Left.Type), IrType.I32, order.Left, order.Right, Truth(order.Left.Type.IsSigned), Width(width));

  private static IrExpr Unary(IrUnary unary, LibraryCalls calls, int width) => unary.Op switch {
    IrUnaryOp.Negate => Helper(calls, "SubtractLimbs", unary.Type, width, new IrConst(unary.Type, 0), unary.Operand),
    IrUnaryOp.NegateChecked => calls.Legalize(new IrBinary(IrBinaryOp.SubtractChecked, new IrConst(unary.Type, 0), unary.Operand)),
    _ => Helper(calls, "NotLimbs", unary.Type, width, unary.Operand)
  };

  /// <summary>
  /// A conversion between integers: a checked one through the check of the library, a signed widening
  /// as the zero-extension the profile writes with the sign filled in above by the helper, any other
  /// kept, as it drops, fills with zeros or reinterprets limbs.
  /// </summary>
  private static IrExpr? Conversion(IrConvert conversion, LibraryCalls calls, int width) {
    var (from, to) = (conversion.Operand.Type, conversion.Type);
    if (conversion.Contract == IrConversion.Trap)
      return calls.Legalize(TrapLibrary.Range(conversion, calls));

    if (!from.IsSigned || to.Bits <= from.Bits || to.Bits < 32 || InByte(conversion.Operand))
      return null;

    // The pattern of the source as an unsigned value of its width, zero-extended to the helper's.
    var unsignedSource = from.Bits switch { 8 => IrType.U8, 16 => IrType.U16, 32 => IrType.U32, _ => IrType.U64 };
    var zeroExtended = new IrConvert(Unsigned(to), from == unsignedSource ? conversion.Operand : new IrConvert(unsignedSource, conversion.Operand));
    var filled = calls.Call("SignExtendLimbs" + Suffix(to), Unsigned(to), zeroExtended, new IrConst(IrType.U8, from.Bits), Width(width));
    return filled.Type == to ? filled : new IrConvert(to, filled);
  }

  /// <summary>A step by one as the call of a lambda that stores the sum or the difference of the helpers.</summary>
  private static IrExpr? Step(IrStep step, LibraryCalls calls, int width) {
    var type = step.Type;
    var op = (step.Increment, step.Trap) switch {
      (true, false) => IrBinaryOp.Add,
      (false, false) => IrBinaryOp.Subtract,
      (true, true) => IrBinaryOp.AddChecked,
      _ => IrBinaryOp.SubtractChecked
    };
    return WideIntegerLibrary.Stepped(step, before => calls.Legalize(new IrBinary(op, before, new IrConst(type, 1))));
  }

}

/// <summary>
/// The operations on integers of 32 and 64 bits a profile of narrow limbs computes itself, besides
/// those on values within a byte and the limb access: what its backend declares as primitives
/// (ADR 0301 §2), which the legalization then keeps.
/// </summary>
[Flags]
public enum NarrowPrimitives {

  /// <summary>Every operation on 32 or 64 bits comes from the library.</summary>
  None = 0,

  /// <summary>
  /// Equality and inequality of two integers: the profile compares their representations at once,
  /// as DOS Batch compares the digits of two values in one <c>IF</c>.
  /// </summary>
  Equality = 1

}
