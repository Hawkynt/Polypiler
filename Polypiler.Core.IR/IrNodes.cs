using System.Collections.Generic;

namespace Polypiler.Core.IR;

/// <summary>A named, typed variable of a function: a parameter or a declared local.</summary>
/// <param name="Name">The identifier as the source wrote it.</param>
/// <param name="Type">The type of every value the variable holds.</param>
public sealed record IrLocal(string Name, IrType Type) {

  /// <summary>
  /// How the variable holds its value (ADR 0013): a value of its own, or a reference to a place - a parameter
  /// passed by reference, or a reference local bound once at its declaration.
  /// </summary>
  public IrLocalMode Mode { get; init; }

  /// <summary>Whether the variable is a reference to a place rather than a value of its own.</summary>
  public bool IsReference => this.Mode != IrLocalMode.Value;

}

/// <summary>An expression; it evaluates its operands left to right and yields a value of <see cref="Type"/>.</summary>
/// <param name="Type">The type of the value, which fixes width, signedness and wrap-around.</param>
public abstract record IrExpr(IrType Type) {

  /// <summary>
  /// Where the expression came from, in order; empty when nothing recorded it. A rewrite through
  /// <c>with</c> or <see cref="IrTree.With(IrExpr, IReadOnlyList{IrExpr})"/> keeps them,
  /// <see cref="IrOrigins"/> carries them to a replacement. They take no part in equality.
  /// </summary>
  public IReadOnlyList<Origin> Origins { get; init; } = [];

  /// <summary>Equality of what the expression means: the kind and the type, without <see cref="Origins"/>.</summary>
  /// <param name="other">The other expression.</param>
  /// <returns>Whether both are of the same kind and type; each kind adds its own parts.</returns>
  public virtual bool Equals(IrExpr? other)
    => ReferenceEquals(this, other) || (other is not null && this.EqualityContract == other.EqualityContract && EqualityComparer<IrType>.Default.Equals(this.Type, other.Type));

  /// <summary>The hash of what <see cref="Equals(IrExpr?)"/> compares.</summary>
  /// <returns>The hash.</returns>
  public override int GetHashCode()
    => unchecked((EqualityComparer<System.Type>.Default.GetHashCode(this.EqualityContract) * -1521134295) + EqualityComparer<IrType>.Default.GetHashCode(this.Type));

  /// <summary>The parts <see cref="object.ToString"/> shows: the type, without <see cref="Origins"/>.</summary>
  /// <param name="builder">The text so far.</param>
  /// <returns>Whether a part was written.</returns>
  protected virtual bool PrintMembers(System.Text.StringBuilder builder) {
    builder.Append("Type = ");
    builder.Append((object)this.Type);
    return true;
  }

}

/// <summary>
/// A constant. Integers carry their numeric value, a <c>u64</c> its 64 bits (so a value above the
/// largest <c>i64</c> is negative here), truth values 0 or 1, floating-point numbers their IEEE 754
/// bits as <see cref="IrOperators.Bits"/> gives them.
/// </summary>
/// <param name="Type">The type of the constant.</param>
/// <param name="Value">The value, within the range of <paramref name="Type"/>.</param>
public sealed record IrConst(IrType Type, long Value) : IrExpr(Type);

/// <summary>
/// A constant of a module: one value, or an array whose elements never change. An array is a table:
/// it can be read, measured and copied from, and nothing else - it is never stored into and never
/// passed on as a value, so that no other name can reach it.
/// </summary>
/// <param name="Name">The name, unique among the constants and functions of the module.</param>
/// <param name="Type">A truth value, a number, or an array of numbers.</param>
/// <param name="Values">The value, or the elements in order, each as an <see cref="IrConst"/> carries it.</param>
public sealed record IrModuleConst(string Name, IrType Type, IReadOnlyList<long> Values) {

  /// <summary>
  /// A constant of the module that is a string or a table of strings: <see cref="Values"/> is empty
  /// and <see cref="Strings"/> holds the value, or the elements in order.
  /// </summary>
  /// <param name="name">The name, unique among the constants and functions of the module.</param>
  /// <param name="type"><see cref="IrType.String"/> or an array of it.</param>
  /// <param name="strings">The value, or the elements in order.</param>
  /// <returns>The constant.</returns>
  public static IrModuleConst OfStrings(string name, IrType type, IReadOnlyList<string> strings) => new(name, type, System.Array.Empty<long>()) { Strings = strings };

  /// <summary>The value or the elements of a constant of strings, otherwise empty.</summary>
  public IReadOnlyList<string> Strings { get; init; } = [];

  /// <summary>Whether code outside the module may read the constant, as the source declares it public (#2601); a target keeps any other to the module.</summary>
  public bool IsPublic { get; init; }

  /// <summary>
  /// Whether the source declares a value that is not a constant of the language, which a caller reads
  /// where it runs rather than copies where it is compiled (#2601, a Kotlin <c>val</c> that is no
  /// <c>const val</c>): a target with such constants writes it as a variable that nothing writes, as
  /// C#'s <c>static readonly</c>. A table is always one.
  /// </summary>
  public bool IsValue { get; init; }

}

/// <summary>
/// A constant string: its code units in order, any of them, also an unpaired surrogate. Its type is
/// <see cref="IrType.String"/>.
/// </summary>
/// <param name="Value">The code units.</param>
public sealed record IrStrConst(string Value) : IrExpr(IrType.String);

/// <summary>The value of a constant of the module, or the table it is.</summary>
/// <param name="Constant">The constant read.</param>
public sealed record IrConstRef(IrModuleConst Constant) : IrExpr(Constant.Type);

/// <summary>The current value of a parameter or local.</summary>
/// <param name="Local">The variable read.</param>
public sealed record IrLocalRef(IrLocal Local) : IrExpr(Local.Type);

/// <summary>The operators with one operand.</summary>
public enum IrUnaryOp {

  /// <summary>
  /// Two's-complement negation of a signed integer, where the smallest value negates to itself, or
  /// the change of sign of a floating-point number.
  /// </summary>
  Negate,

  /// <summary>Negation of a signed integer that traps on the smallest value, which has no negative.</summary>
  NegateChecked,

  /// <summary>Bitwise complement of a 32- or 64-bit integer.</summary>
  BitNot,

  /// <summary>Negation of a truth value.</summary>
  LogicalNot

}

/// <summary>An operator applied to one operand; the result has the operand's type.</summary>
/// <param name="Op">The operator.</param>
/// <param name="Operand">The operand.</param>
public sealed record IrUnary(IrUnaryOp Op, IrExpr Operand) : IrExpr(Operand.Type);

/// <summary>The operators with two operands.</summary>
public enum IrBinaryOp {

  /// <summary>Addition: modulo 2^width for integers, rounded to nearest even for floating point.</summary>
  Add,

  /// <summary>Subtraction: modulo 2^width for integers, rounded to nearest even for floating point.</summary>
  Subtract,

  /// <summary>
  /// Multiplication: modulo 2^width for integers, rounded to nearest even for floating point. It is
  /// never fused with an addition.
  /// </summary>
  Multiply,

  /// <summary>Addition of integers that traps when the sum is not a value of the type.</summary>
  AddChecked,

  /// <summary>Subtraction of integers that traps when the difference is not a value of the type.</summary>
  SubtractChecked,

  /// <summary>Multiplication of integers that traps when the product is not a value of the type.</summary>
  MultiplyChecked,

  /// <summary>
  /// Division. Of integers it truncates towards zero and traps on a zero divisor and on the one signed
  /// quotient that does not fit (smallest value divided by -1). Of floating-point numbers it follows
  /// IEEE 754 and never traps.
  /// </summary>
  Divide,

  /// <summary>
  /// Remainder with the sign of the dividend, the quotient truncated; of integers it traps exactly
  /// where <see cref="Divide"/> does, of floating-point numbers never.
  /// </summary>
  Remainder,

  /// <summary>Bitwise and.</summary>
  And,

  /// <summary>Bitwise or.</summary>
  Or,

  /// <summary>Bitwise exclusive or.</summary>
  Xor,

  /// <summary>Shift left by the low 5 bits of the <c>i32</c> count, the low 6 bits for a 64-bit value.</summary>
  ShiftLeft,

  /// <summary>Shift right by the masked count: arithmetic on a signed value, logical on an unsigned one.</summary>
  ShiftRight,

  /// <summary>Shift right by the masked count, filling with zeros whatever the signedness.</summary>
  ShiftRightLogical,

  /// <summary>Equality of two numbers of one type or two truth values; a NaN equals nothing.</summary>
  Equal,

  /// <summary>Inequality of two numbers of one type or two truth values.</summary>
  NotEqual,

  /// <summary>Less than, in the signedness of the operands; false when an operand is a NaN, like every ordering.</summary>
  Less,

  /// <summary>Less than or equal, in the signedness of the operands.</summary>
  LessOrEqual,

  /// <summary>Greater than, in the signedness of the operands.</summary>
  Greater,

  /// <summary>Greater than or equal, in the signedness of the operands.</summary>
  GreaterOrEqual,

  /// <summary>Conjunction that evaluates the right operand only when the left one is true.</summary>
  LogicalAnd,

  /// <summary>Disjunction that evaluates the right operand only when the left one is false.</summary>
  LogicalOr

}

/// <summary>
/// An operator applied to two operands. Arithmetic, bitwise and shift operators yield the type of the
/// left operand; comparisons and the logical operators yield a truth value.
/// </summary>
/// <param name="Op">The operator.</param>
/// <param name="Left">The operand evaluated first.</param>
/// <param name="Right">The operand evaluated second.</param>
public sealed record IrBinary(IrBinaryOp Op, IrExpr Left, IrExpr Right)
  : IrExpr(Op >= IrBinaryOp.Equal ? IrType.Bool : Left.Type);

/// <summary>What a conversion does with a value the target type cannot hold.</summary>
public enum IrConversion {

  /// <summary>The value modulo 2^width of the target type.</summary>
  Wrap,

  /// <summary>The conversion traps with an integer overflow; a NaN traps as well.</summary>
  Trap,

  /// <summary>
  /// A floating-point number is truncated towards zero and becomes the smallest or largest value of
  /// the integer type when it lies outside; a NaN becomes 0.
  /// </summary>
  Saturate

}

/// <summary>
/// A conversion between numeric types. Between integers it wraps or traps; from floating point to
/// an integer it saturates or traps; to floating point it rounds to nearest even, has no value it
/// cannot convert and carries <see cref="IrConversion.Wrap"/>. A truth value becomes the integer 1 or 0,
/// with the same contract.
/// </summary>
/// <param name="Type">The target type.</param>
/// <param name="Operand">The value converted.</param>
/// <param name="Contract">What happens to a value outside the target type.</param>
public sealed record IrConvert(IrType Type, IrExpr Operand, IrConversion Contract) : IrExpr(Type) {

  /// <summary>A conversion that wraps around.</summary>
  /// <param name="type">The target type.</param>
  /// <param name="operand">The value converted.</param>
  public IrConvert(IrType type, IrExpr operand) : this(type, operand, IrConversion.Wrap) { }

}

/// <summary>A choice that evaluates the condition and then exactly one of the two branches.</summary>
/// <param name="Condition">The truth value deciding the branch.</param>
/// <param name="WhenTrue">The value when the condition holds.</param>
/// <param name="WhenFalse">The value when it does not.</param>
public sealed record IrConditional(IrExpr Condition, IrExpr WhenTrue, IrExpr WhenFalse) : IrExpr(WhenTrue.Type);

/// <summary>An element of an array or of a view; traps when the index is outside it.</summary>
/// <param name="Array">The array or view read.</param>
/// <param name="Index">The zero-based index.</param>
public sealed record IrArrayLoad(IrExpr Array, IrExpr Index) : IrExpr(Array.Type.Element ?? IrType.Void);

/// <summary>The number of elements of an array, as an <c>i32</c>.</summary>
/// <param name="Array">The array measured.</param>
public sealed record IrArrayLength(IrExpr Array) : IrExpr(IrType.I32);

/// <summary>A new array whose elements are all zero; traps on a negative length.</summary>
/// <param name="Type">The array type.</param>
/// <param name="Length">The number of elements.</param>
public sealed record IrNewArray(IrType Type, IrExpr Length) : IrExpr(Type);

/// <summary>A call of another function of the same module; arguments are evaluated left to right.</summary>
/// <param name="Function">The name of the function called.</param>
/// <param name="Type">The return type of that function.</param>
/// <param name="Arguments">One argument per parameter.</param>
public sealed record IrCall(string Function, IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type);

/// <summary>
/// A step by one as an expression. The target is a variable or an array element, whose array and
/// index are evaluated once; the target is read, one is added or subtracted in the type of the target
/// and the result is stored. A result outside an integer type wraps around or, when
/// <paramref name="Trap"/> is set, traps before anything is stored.
/// </summary>
/// <param name="Target">An <see cref="IrLocalRef"/> or an <see cref="IrArrayLoad"/> of a numeric type.</param>
/// <param name="Increment">Whether one is added; otherwise it is subtracted.</param>
/// <param name="Postfix">Whether the expression yields the value from before the step, otherwise the new one.</param>
/// <param name="Trap">Whether an integer result outside the type traps instead of wrapping around.</param>
public sealed record IrStep(IrExpr Target, bool Increment, bool Postfix, bool Trap) : IrExpr(Target.Type);

/// <summary>
/// A new value of a struct, built from one value per field in declaration order; the arguments are
/// evaluated in that order.
/// <para>
/// A struct is a value, never a reference. This is stated here once for every node of the IR and
/// every implementation of it: every read of a struct value - of a variable, a parameter, an array
/// element or a field - yields a copy, so an assignment, an argument, a returned value, a store into
/// an array and a load from one each copy the value, and two variables never share one. A write of a
/// field through a place (<see cref="IrFieldStore"/>) changes that place alone; a field of an array
/// element is a field of the element itself, not of a copy of it. A field of an array type holds the
/// array by reference, as every array is held. Two struct values are equal when
/// <see cref="IrStructEquals"/> says so; the default value has every field zero or false.
/// </para>
/// </summary>
/// <param name="Type">The struct type.</param>
/// <param name="Arguments">The value of every field, in declaration order.</param>
public sealed record IrStructNew(IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type);

/// <summary>
/// The default value of a struct: every number zero, every truth value false, every struct field its
/// own default. A struct with a field of an array type has none.
/// </summary>
/// <param name="Type">The struct type.</param>
public sealed record IrStructDefault(IrType Type) : IrExpr(Type);

/// <summary>
/// The value of a field. The target is evaluated first; when it is a place - a variable, a
/// parameter, an array element or a field of a place - the field is read there, and only the field
/// is copied, as every read of a struct value is. The target may also be a reference to an object,
/// whose field is read in the object; a <c>null</c> reference traps (see <see cref="IrNew"/>).
/// </summary>
/// <param name="Target">A value of a struct type or a reference to a class that has the field.</param>
/// <param name="Field">The field, one of the target type's own.</param>
public sealed record IrFieldLoad(IrExpr Target, IrField Field) : IrExpr(Field.Type);

/// <summary>
/// Field-wise equality of two values of one struct type, the fields compared in declaration order:
/// numbers of an integer type and truth values by value, floating-point numbers as
/// <c>double.Equals</c> compares them - a NaN equals a NaN, and <c>+0.0</c> equals <c>-0.0</c> -
/// a struct field recursively, and an array field by identity. Both operands are evaluated, left first.
/// Of a record class (<see cref="IrClassType.IsRecord"/>) two references are compared: two <c>null</c>s
/// are equal, <c>null</c> and an object are not, and two objects are when their fields are, an object
/// field by this same equality.
/// </summary>
/// <param name="Left">The value evaluated first.</param>
/// <param name="Right">The value evaluated second.</param>
public sealed record IrStructEquals(IrExpr Left, IrExpr Right) : IrExpr(IrType.Bool);

/// <summary>The operations an <see cref="IrIntrinsic"/> performs.</summary>
public enum IrIntrinsicOp {

  /// <summary>A new array holding the arguments in order; the type of the node is the array type.</summary>
  ArrayOf,

  /// <summary>
  /// <c>(source, sourceIndex, target, targetIndex, length)</c>: copies a range between two arrays of
  /// one type as if through a buffer, so that overlapping ranges of one array are safe. Traps with an
  /// index out of range, before anything is copied, when a range is not inside its array.
  /// </summary>
  ArrayCopy,

  /// <summary><c>(array, value)</c>: stores the value in every element.</summary>
  ArrayFill,

  /// <summary><c>(array)</c>: stores zero in every element.</summary>
  ArrayClear,

  /// <summary>
  /// The absolute value of an integer or a floating-point number; an unsigned integer is its own.
  /// The smallest value of a signed integer type has none and traps with an integer overflow.
  /// </summary>
  Abs,

  /// <summary>The smaller of two numbers of one type; of floating-point numbers a NaN if either is one, and -0 before +0.</summary>
  Min,

  /// <summary>The larger of two numbers of one type; of floating-point numbers a NaN if either is one, and +0 after -0.</summary>
  Max,

  /// <summary>
  /// -1, 0 or 1 as an <c>i32</c> for a negative, zero or positive integer or floating-point number.
  /// A NaN has no sign and traps with an invalid operation.
  /// </summary>
  Sign,

  /// <summary>The square root of a floating-point number, correctly rounded.</summary>
  Sqrt,

  /// <summary>The largest integral floating-point number that is not larger than the operand.</summary>
  Floor,

  /// <summary>The smallest integral floating-point number that is not smaller than the operand.</summary>
  Ceiling,

  /// <summary>The operand without its fraction.</summary>
  Truncate,

  /// <summary>The nearest integral floating-point number; a tie goes to the even one.</summary>
  RoundEven,

  /// <summary>The nearest integral floating-point number; a tie goes away from zero.</summary>
  RoundAway,

  /// <summary><c>(value, count)</c>: an integer rotated left by the <c>i32</c> count modulo its width, a negative count included.</summary>
  RotateLeft,

  /// <summary><c>(value, count)</c>: an integer rotated right by the <c>i32</c> count modulo its width.</summary>
  RotateRight,

  /// <summary>The number of set bits of an integer, as an <c>i32</c>; of a signed one those of its bit pattern.</summary>
  PopCount,

  /// <summary>The number of zero bits above the highest set bit of an integer, as an <c>i32</c>; the width for 0.</summary>
  LeadingZeroCount,

  /// <summary>The number of zero bits below the lowest set bit of an integer, as an <c>i32</c>; the width for 0.</summary>
  TrailingZeroCount,

  /// <summary>The position of the highest set bit of the bit pattern of an integer, as an <c>i32</c>; 0 for 0.</summary>
  Log2,

  /// <summary>The full product of two <c>i32</c> as an <c>i64</c>, or of two <c>u32</c> as a <c>u64</c>.</summary>
  BigMul,

  /// <summary>The IEEE 754 bits of an <c>f64</c> as an <c>i64</c>, or of an <c>f32</c> as an <c>i32</c>.</summary>
  FloatBits,

  /// <summary>The <c>f64</c> with the bits of an <c>i64</c>, or the <c>f32</c> with the bits of an <c>i32</c>.</summary>
  BitsFloat,

  /// <summary>
  /// The nearest integral floating-point number; a tie goes to the larger one, towards positive
  /// infinity. A number between -0.5 and zero, -0.5 included, becomes the negative zero. It is
  /// ECMA-262's <c>Math.round</c>.
  /// </summary>
  RoundHalfUp,

  /// <summary>
  /// ECMA-262's <c>ToInt32</c> of an <c>f64</c>, as an <c>i32</c>: the number without its fraction,
  /// modulo 2^32, read as a signed integer. A NaN and both infinities become 0. No value traps, and
  /// a number beyond 2^53 is reduced exactly, which no conversion with a contract does.
  /// </summary>
  ToInt32,

  /// <summary>ECMA-262's <c>ToUint32</c> of an <c>f64</c>, as a <c>u32</c>: like <see cref="ToInt32"/>, read as an unsigned integer.</summary>
  ToUint32,

  // The integer and bit operations that IntegerOperations defines, each on every integer type.

  /// <summary>Whether an integer has an odd number of set bits: 1 or 0 as an <c>i32</c>.</summary>
  Parity,

  /// <summary>An integer with its bytes in the opposite order; one of 8 bits is itself.</summary>
  ByteSwap,

  /// <summary>An integer with its bits in the opposite order.</summary>
  BitReverse,

  /// <summary>Whether an integer is a power of two, as a truth value; never 0 and never a negative value.</summary>
  IsPow2,

  /// <summary>The smallest power of two not below the bit pattern of an integer, modulo 2^width; 0 for 0.</summary>
  RoundUpPow2,

  /// <summary><c>(a, b)</c>: the upper half of the product of two integers in twice their width, signed or unsigned as their type.</summary>
  MulHigh,

  /// <summary><c>(a, b)</c>: the quotient rounded towards negative infinity; it traps where <see cref="IrBinaryOp.Divide"/> does.</summary>
  DivFloor,

  /// <summary><c>(a, b)</c>: the remainder of <see cref="DivFloor"/>, with the sign of the divisor; it traps where <see cref="IrBinaryOp.Divide"/> does.</summary>
  ModFloor,

  /// <summary><c>(a, b)</c>: the quotient of the Euclidean division; it traps where <see cref="IrBinaryOp.Divide"/> does.</summary>
  DivEuclid,

  /// <summary><c>(a, b)</c>: the remainder of the Euclidean division, never negative; it traps where <see cref="IrBinaryOp.Divide"/> does.</summary>
  ModEuclid,

  /// <summary>
  /// <c>(value, low, high)</c>: the value within two bounds; a low bound above the high one traps with an
  /// invalid operation. Of floating-point numbers as <c>Math.Clamp</c> computes it: a NaN value is
  /// returned, a NaN bound ignored.
  /// </summary>
  Clamp,

  /// <summary>The absolute value of an integer modulo 2^width: the smallest value of a signed type is its own.</summary>
  AbsWrap,

  /// <summary><c>(a, b)</c>: the sum of two integers, the nearest value of the type when it lies outside.</summary>
  AddSaturate,

  /// <summary><c>(a, b)</c>: the difference of two integers, the nearest value of the type when it lies outside.</summary>
  SubSaturate,

  /// <summary><c>(a, b)</c>: the product of two integers, the nearest value of the type when it lies outside.</summary>
  MulSaturate,

  /// <summary><c>(a, b, carry)</c>: the low word of <c>a + b + carry</c> of an unsigned type, the carry a truth value.</summary>
  AddCarry,

  /// <summary><c>(a, b, carry)</c>: whether <c>a + b + carry</c> of an unsigned type reaches 2^width, as a truth value.</summary>
  CarryOut,

  /// <summary><c>(a, b, borrow)</c>: the low word of <c>a - b - borrow</c> of an unsigned type, the borrow a truth value.</summary>
  SubBorrow,

  /// <summary><c>(a, b, borrow)</c>: whether <c>a - b - borrow</c> of an unsigned type is negative, as a truth value.</summary>
  BorrowOut,

  /// <summary><c>(a, b)</c>: whether the sum of two integers is not a value of their type, as a truth value; it never traps.</summary>
  AddOverflows,

  /// <summary><c>(a, b)</c>: whether the difference of two integers is not a value of their type; it never traps.</summary>
  SubOverflows,

  /// <summary><c>(a, b)</c>: whether the product of two integers is not a value of their type; it never traps.</summary>
  MulOverflows,

  /// <summary>
  /// <c>(value, start, length)</c>: the field of <c>length</c> bits from bit <c>start</c> on, at the
  /// bottom with zeros above; a field outside the width traps with an invalid operation.
  /// </summary>
  ExtractBits,

  /// <summary>
  /// <c>(value, field, start, length)</c>: the value with that field replaced by the lowest bits of
  /// <c>field</c>; a field outside the width traps with an invalid operation.
  /// </summary>
  InsertBits,

  /// <summary><c>(value, position)</c>: whether one bit is set, as a truth value; a position outside the width traps with an invalid operation.</summary>
  TestBit,

  /// <summary><c>(value, position)</c>: the value with one bit set; a position outside the width traps with an invalid operation.</summary>
  SetBit,

  /// <summary><c>(value, position)</c>: the value with one bit cleared; a position outside the width traps with an invalid operation.</summary>
  ClearBit,

  /// <summary><c>(value, position)</c>: the value with one bit inverted; a position outside the width traps with an invalid operation.</summary>
  ToggleBit,

  /// <summary>
  /// <c>(count)</c>: the integer of the type of the node whose lowest <c>count</c> bits are set, all
  /// ones for the width; a count outside 0 to the width traps with an invalid operation.
  /// </summary>
  LowMask,

  /// <summary>The lowest set bit of an integer alone, <c>x &amp; -x</c>.</summary>
  IsolateLowestSet,

  /// <summary>An integer without its lowest set bit, <c>x &amp; (x - 1)</c>.</summary>
  ClearLowestSet,

  /// <summary>The bits of an integer up to and including its lowest set bit, <c>x ^ (x - 1)</c>; all ones for 0.</summary>
  MaskToLowestSet,

  /// <summary><c>(value, bits)</c>: the lowest <c>bits</c> bits extended by their sign; <c>bits</c> outside 1 to the width traps with an invalid operation.</summary>
  SignExtend,

  /// <summary><c>(value, bits)</c>: the lowest <c>bits</c> bits with zeros above; <c>bits</c> outside 1 to the width traps with an invalid operation.</summary>
  ZeroExtend,

  /// <summary>
  /// <c>(array, index)</c>: the integer of 16, 32 or 64 bits, or the IEEE 754 binary32 or binary64
  /// number, of the type of the node whose bytes stand in a <c>u8[]</c> from the index on, the lowest
  /// first. A byte outside the array traps with an index out of range.
  /// </summary>
  LoadLittle,

  /// <summary><c>(array, index)</c>: like <see cref="LoadLittle"/>, the highest byte first.</summary>
  LoadBig,

  /// <summary>
  /// <c>(array, index, value)</c>: writes the bytes of an integer of 16, 32 or 64 bits, or the IEEE 754
  /// encoding of an <c>f32</c> or <c>f64</c>, into a <c>u8[]</c> from the index on, the lowest first.
  /// A byte outside the array traps with an index out of range before anything is written.
  /// </summary>
  StoreLittle,

  /// <summary><c>(array, index, value)</c>: like <see cref="StoreLittle"/>, the highest byte first.</summary>
  StoreBig,

  /// <summary><c>(x, y, z)</c>: <c>x * y + z</c> of floating-point numbers, rounded once.</summary>
  FusedMultiplyAdd,

  /// <summary><c>(x, y)</c>: the remainder of IEEE 754 §5.3.1, <c>x - n * y</c> with <c>n</c> the integer nearest to <c>x / y</c>; exact.</summary>
  IeeeRemainder,

  /// <summary>The reciprocal <c>1 / x</c> of a floating-point number, rounded once.</summary>
  Reciprocal,

  /// <summary>
  /// <c>(x, digits, mode)</c>: a floating-point number rounded to decimal digits as .NET's
  /// <c>Math.Round</c> does; the mode is a constant of <c>MidpointRounding</c>, and digits outside
  /// 0 to 15 (0 to 6 for <c>f32</c>) trap with an invalid operation.
  /// </summary>
  RoundDigits,

  /// <summary><c>(x, y)</c>: the magnitude of <c>x</c> with the sign bit of <c>y</c>.</summary>
  CopySign,

  /// <summary><c>(x, y)</c>: the operand of the smaller magnitude, a NaN if either is one, the negative one of equal magnitudes.</summary>
  MinMagnitude,

  /// <summary><c>(x, y)</c>: the operand of the larger magnitude, a NaN if either is one, the positive one of equal magnitudes.</summary>
  MaxMagnitude,

  /// <summary><c>(x, y)</c>: the smaller operand, a NaN operand ignored, -0 before +0.</summary>
  MinNumber,

  /// <summary><c>(x, y)</c>: the larger operand, a NaN operand ignored, +0 after -0.</summary>
  MaxNumber,

  /// <summary><c>(x, n)</c>: <c>x * 2^n</c> with an <c>i32</c> exponent, rounded once.</summary>
  ScaleB,

  /// <summary>The binary exponent of a floating-point number as an <c>i32</c>; the smallest <c>i32</c> for zero, the largest for an infinity or a NaN.</summary>
  ILogB,

  /// <summary>The next floating-point number towards positive infinity, as <c>Math.BitIncrement</c>.</summary>
  BitIncrement,

  /// <summary>The next floating-point number towards negative infinity, as <c>Math.BitDecrement</c>.</summary>
  BitDecrement,

  /// <summary>The fraction of C's <c>frexp</c>: the number scaled by a power of two into [0.5, 1) in magnitude.</summary>
  Fraction,

  /// <summary>The exponent of C's <c>frexp</c>, as an <c>i32</c>; 0 for a zero, an infinity and a NaN.</summary>
  Exponent,

  /// <summary>Whether a floating-point number is a NaN.</summary>
  IsNaN,

  /// <summary>Whether a floating-point number is an infinity.</summary>
  IsInfinity,

  /// <summary>Whether a floating-point number is finite.</summary>
  IsFinite,

  /// <summary>Whether the sign bit of a floating-point number is set, of -0 and of a NaN as well.</summary>
  IsNegative,

  /// <summary>Whether a floating-point number is normal.</summary>
  IsNormal,

  /// <summary>Whether a floating-point number is subnormal.</summary>
  IsSubnormal,

  /// <summary>Whether a floating-point number is finite and integral.</summary>
  IsInteger,

  /// <summary>An angle in degrees in radians: <c>(x * pi) / 180</c>, two operations as .NET computes it.</summary>
  DegreesToRadians,

  /// <summary>An angle in radians in degrees: <c>(x * 180) / pi</c>, two operations as .NET computes it.</summary>
  RadiansToDegrees,

  /// <summary><c>(a, b, t)</c>: <c>a + (b - a) * t</c>, the three operations in that order.</summary>
  Lerp,

  /// <summary>The cube root; contract <c>ulp(1)</c>.</summary>
  Cbrt,

  /// <summary><c>(x, y)</c>: <c>sqrt(x^2 + y^2)</c> without overflow; an infinity wins over a NaN; contract <c>ulp(1)</c>.</summary>
  Hypot,

  /// <summary>The reciprocal square root <c>1 / sqrt(x)</c>, rounded once; contract <c>ulp(1)</c>.</summary>
  ReciprocalSqrt,

  /// <summary>The sine of a floating-point number in radians; contract <c>ulp(1)</c>.</summary>
  Sin,

  /// <summary>The cosine of a floating-point number in radians; contract <c>ulp(1)</c>.</summary>
  Cos,

  /// <summary>The hyperbolic sine; contract <c>ulp(2)</c>.</summary>
  Sinh,

  /// <summary>The hyperbolic cosine; contract <c>ulp(2)</c>.</summary>
  Cosh,

  /// <summary>The hyperbolic tangent; contract <c>ulp(2)</c>.</summary>
  Tanh,

  /// <summary>e raised to a floating-point number; contract <c>ulp(1)</c>.</summary>
  Exp,

  /// <summary>2 raised to a floating-point number; contract <c>ulp(1)</c>.</summary>
  Exp2,

  /// <summary>10 raised to a floating-point number; contract <c>ulp(1)</c>.</summary>
  Exp10,

  /// <summary><c>e^x - 1</c> without the cancellation near zero; contract <c>ulp(1)</c>.</summary>
  ExpM1,

  /// <summary>The tangent of a floating-point number in radians; contract <c>ulp(1)</c>.</summary>
  Tan,

  /// <summary>The arcsine, in [-pi/2, pi/2]; a NaN outside [-1, 1]; contract <c>ulp(1)</c>.</summary>
  Asin,

  /// <summary>The arccosine, in [0, pi]; a NaN outside [-1, 1]; contract <c>ulp(1)</c>.</summary>
  Acos,

  /// <summary>The arctangent, in [-pi/2, pi/2]; contract <c>ulp(1)</c>.</summary>
  Atan,

  /// <summary><c>(y, x)</c>: the angle of the point (x, y), in [-pi, pi], with the signs of IEEE 754 §9.2.1; contract <c>ulp(1)</c>.</summary>
  Atan2,

  /// <summary>The inverse hyperbolic sine; contract <c>ulp(1)</c>.</summary>
  Asinh,

  /// <summary>The inverse hyperbolic cosine; a NaN below 1; contract <c>ulp(1)</c>.</summary>
  Acosh,

  /// <summary>The inverse hyperbolic tangent; infinite at -1 and 1, a NaN outside; contract <c>ulp(1)</c>.</summary>
  Atanh,

  /// <summary>The natural logarithm; -infinity at zero, a NaN below; contract <c>ulp(1)</c>.</summary>
  Log,

  /// <summary>The logarithm to base 10; contract <c>ulp(1)</c>.</summary>
  Log10,

  /// <summary><c>ln(1 + x)</c> without the cancellation near zero; contract <c>ulp(1)</c>.</summary>
  Log1P,

  /// <summary><c>(a, b)</c>: the logarithm of <c>a</c> to base <c>b</c> as .NET defines it, <c>Log(a) / Log(b)</c> after its special cases; contract <c>ulp(2)</c>.</summary>
  LogBase,

  /// <summary><c>(x, y)</c>: <c>x</c> raised to <c>y</c> with the special cases of IEEE 754 §9.2.1; contract <c>ulp(1)</c>.</summary>
  Pow,

  /// <summary><c>(x, y)</c>: ECMA-262's exponentiation: <see cref="Pow"/>, except that a NaN exponent and <c>(±1, ±infinity)</c> give a NaN; contract <c>ulp(1)</c>.</summary>
  PowEcma,

  /// <summary><c>(x, n)</c>: the <c>n</c>-th root of IEEE 754 §9.2 for an <c>i32</c> <c>n</c>; contract <c>ulp(1)</c>.</summary>
  RootN,

  /// <summary><c>(x, n)</c>: <c>x</c> raised to an <c>i32</c> <c>n</c>, <see cref="Pow"/> at the exponent's value (#649); contract <c>ulp(1)</c>.</summary>
  PowInteger,

  // The views of #1325: docs/reference/views.md.

  /// <summary>
  /// <c>(source)</c>, <c>(source, start)</c> or <c>(source, start, length)</c>: a view of an array or of another
  /// view, the whole of it, or the elements from <c>start</c> on, to its end or <c>length</c> of them. A range outside the source traps with an argument out of
  /// range. A writable view is never made of a read-only one.
  /// </summary>
  ViewOf,

  /// <summary>
  /// <c>(view, start)</c> or <c>(view, start, length)</c>: the part of a view from <c>start</c> on, to its end or
  /// <c>length</c> elements of it, of the same type; a range outside it traps with an argument out of range.
  /// </summary>
  Slice,

  /// <summary><c>(view)</c>: the number of elements of a view, as an <c>i32</c>.</summary>
  ViewLength,

  /// <summary>
  /// <c>(length)</c>: a writable view of a new run of zeros of the element type of the node, which lives no
  /// longer than the function; a negative length traps with an integer overflow, as an array's does.
  /// </summary>
  StackAlloc,

  /// <summary>
  /// <c>(source, target)</c>: copies every element of a view to the start of a writable one of the same
  /// element type, as if through a buffer, so that overlapping views are safe; a target shorter than the
  /// source traps with an argument out of range before anything is copied.
  /// </summary>
  ViewCopy,

  /// <summary><c>(source, target)</c>: <see cref="ViewCopy"/> when the target is long enough, then true; false and nothing copied otherwise.</summary>
  ViewTryCopy,

  /// <summary><c>(view, value)</c>: stores the value in every element of a writable view.</summary>
  ViewFill,

  /// <summary>
  /// <c>(a, b)</c>: whether two views of one element type have the same length and equal elements, a
  /// floating-point element compared as <c>double.Equals</c> compares it: a NaN equals a NaN, and
  /// <c>+0.0</c> equals <c>-0.0</c>.
  /// </summary>
  ViewEqual,

  /// <summary><c>(view)</c>: a new array holding the elements of a view.</summary>
  ViewToArray,

  /// <summary>
  /// <c>(view)</c>: the bytes of a view read as elements of another number type, the lowest byte first,
  /// whatever the host's order: a view of the same memory, of the same writability, whose length is the
  /// number of whole elements the bytes hold.
  /// </summary>
  Reinterpret,

  // The strings of #1314: docs/reference/string-operations.md.

  /// <summary><c>str → i32</c>: the number of code units.</summary>
  StrLength,

  /// <summary><c>(str, i32) → u16</c>: the code unit at an index; traps <see cref="IrTrap.IndexOutOfRange"/> outside <c>[0, length)</c>.</summary>
  StrCodeUnitAt,

  /// <summary><c>(str, str, …) → str</c>: two or more strings one after the other.</summary>
  StrConcat,

  /// <summary><c>u16 → str</c>: the string of one code unit.</summary>
  StrFromCodeUnit,

  /// <summary><c>(u16[], i32 start, i32 length) → str</c>: the code units of a range of an array, of all of it without a range; traps <see cref="IrTrap.IndexOutOfRange"/> outside the array.</summary>
  StrFromCodeUnits,

  /// <summary><c>str → u16[]</c>: a new array of the code units.</summary>
  StrToCodeUnits,

  /// <summary><c>(u16, i32) → str</c> or <c>(str, i32) → str</c>: a code unit or a string the given number of times; traps <see cref="IrTrap.IntegerOverflow"/> for a negative count.</summary>
  StrRepeat,

  /// <summary><c>(str, i32 start, i32 length) → str</c>, or <c>(str, i32 start)</c> up to the end: traps <see cref="IrTrap.IndexOutOfRange"/> unless <c>0 ≤ start</c>, <c>0 ≤ length</c> and <c>start + length ≤ StrLength</c>.</summary>
  StrSubstring,

  /// <summary><c>(str, str) → bool</c>: the same code units in the same order.</summary>
  StrEquals,

  /// <summary><c>(str, str) → i32</c>: -1, 0 or 1 by the first code unit that differs, a proper prefix first.</summary>
  StrCompareOrdinal,

  /// <summary><c>(str, str | u16, i32 from) → i32</c>: the first start at or after <c>from</c> (0 without it) of the needle, -1 when there is none; traps <see cref="IrTrap.IndexOutOfRange"/> outside <c>[0, length]</c>.</summary>
  StrIndexOf,

  /// <summary><c>(str, str | u16, i32 from) → i32</c>: the last start at or before <c>from</c> (the length without it) of the needle, -1 when there is none; traps <see cref="IrTrap.IndexOutOfRange"/> outside <c>[0, length]</c>.</summary>
  StrLastIndexOf,

  /// <summary><c>(str, str | u16) → bool</c>: whether the string begins with the needle.</summary>
  StrStartsWith,

  /// <summary><c>(str, str | u16) → bool</c>: whether the string ends with the needle.</summary>
  StrEndsWith,

  /// <summary><c>(str, str | u16) → bool</c>: whether the needle stands anywhere in the string.</summary>
  StrContains,

  /// <summary><c>(str, str, str) → str</c> or <c>(str, u16, u16) → str</c>: every occurrence replaced, left to right; traps <see cref="IrTrap.InvalidOperation"/> for an empty needle.</summary>
  StrReplaceAll,

  /// <summary><c>(str, str, str) → str</c>: the first occurrence replaced; an empty needle stands at 0.</summary>
  StrReplaceFirst,

  /// <summary><c>(str, str | u16, i32 limit) → str[]</c>: the parts between the separators, at most <c>limit</c> of them when it is not negative; an empty separator splits between every code unit.</summary>
  StrSplit,

  /// <summary><c>(str, str[]) → str</c>: the elements with the separator between each two.</summary>
  StrJoin,

  /// <summary><c>(str, i32 set) → str</c>: without the white space of a <see cref="WhitespaceSet"/>, a constant, at both ends.</summary>
  StrTrim,

  /// <summary><c>(str, i32 set) → str</c>: without the white space of a <see cref="WhitespaceSet"/> at the start.</summary>
  StrTrimStart,

  /// <summary><c>(str, i32 set) → str</c>: without the white space of a <see cref="WhitespaceSet"/> at the end.</summary>
  StrTrimEnd,

  /// <summary><c>(str, i32 length, str filler) → str</c>: the filler repeated in front up to the length, its last copy cut to fit; the string itself when it is as long or the filler is empty.</summary>
  StrPadStart,

  /// <summary><c>(str, i32 length, str filler) → str</c>: as <see cref="StrPadStart"/>, at the end.</summary>
  StrPadEnd,

  /// <summary><c>(str, i32) → i32</c>: ECMA-262's <c>codePointAt</c>, a pair of surrogates as one code point; traps <see cref="IrTrap.IndexOutOfRange"/> outside <c>[0, length)</c>.</summary>
  StrCodePointAt,

  /// <summary><c>(str, i32) → i32</c>: the code units of the code point at an index, 2 for a pair of surrogates and 1 otherwise; traps <see cref="IrTrap.IndexOutOfRange"/> outside <c>[0, length)</c>.</summary>
  StrNextCodePoint,

  // The conversions between numbers and text of #1315: docs/reference/number-text.md.

  /// <summary><c>f64 | integer → str</c>: ECMA-262's <c>Number::toString(x, 10)</c>, the shortest digits in the layout of JavaScript; a 64-bit integer as <c>BigInt</c> prints it.</summary>
  FormatEcma,

  /// <summary><c>f64 | f32 | integer → str</c>: .NET's <c>ToString(CultureInfo.InvariantCulture)</c> from .NET Core 3.0 on, the shortest digits in the layout of .NET.</summary>
  FormatDotNet,

  /// <summary><c>bool → str</c>: <c>"true"</c> or <c>"false"</c>, as JavaScript spells them.</summary>
  FormatBoolEcma,

  /// <summary><c>bool → str</c>: <c>"True"</c> or <c>"False"</c>, as .NET spells them.</summary>
  FormatBoolDotNet,

  /// <summary><c>(integer, i32 radix, i32 minDigits, bool upper, i32 mode) → str</c>: the digits of a radix, padded with zeros, in a <see cref="RadixMode"/>; every argument but the first a constant.</summary>
  FormatRadix,

  /// <summary><c>(f64, i32 digits) → str</c>: ECMA-262's <c>toFixed</c>, the exact value rounded to 0 to 100 digits, a tie to the larger magnitude.</summary>
  FixedEcma,

  /// <summary><c>(f64, i32 digits) → str</c>: .NET's <c>ToString("F&lt;n&gt;")</c>, the exact value rounded to 0 to 15 digits, a tie to the even digit.</summary>
  FixedDotNet,

  /// <summary><c>str → f64</c>: ECMA-262's <c>StringToNumber</c> (<c>Number(s)</c>, <c>+s</c>); a text of no number is a NaN.</summary>
  ParseNumberEcma,

  /// <summary><c>str → f64</c>: ECMA-262's <c>parseFloat</c>, the longest prefix that is a number; a NaN without one.</summary>
  ParseFloatEcma,

  /// <summary><c>(str) → f64</c> or <c>(str, i32 radix) → f64</c>: ECMA-262's <c>parseInt</c>.</summary>
  ParseIntEcma,

  /// <summary><c>str → integer | f64 | f32</c>: .NET's <c>Parse(s, CultureInfo.InvariantCulture)</c>; traps <see cref="IrTrap.InvalidFormat"/> on a malformed text and <see cref="IrTrap.IntegerOverflow"/> on an integer outside its type.</summary>
  ParseDotNet,

  // The enums of #1318: docs/reference/enums.md.

  /// <summary><c>E → str</c>: .NET's <c>Enum.ToString()</c>, the name of the value, for <c>[Flags]</c> the names of the flags it consists of, else its decimal digits.</summary>
  EnumToString,

  /// <summary><c>E → bool</c>: .NET's <c>Enum.IsDefined</c>, whether a member has exactly the value.</summary>
  EnumIsDefined,

  /// <summary><c>(str, bool ignoreCase) → E</c>: .NET's <c>Enum.Parse</c>; traps <see cref="IrTrap.InvalidFormat"/> for a text of no member and <see cref="IrTrap.IntegerOverflow"/> for a number outside the underlying type.</summary>
  EnumParse,

  /// <summary><c>(E, E) → bool</c>: .NET's <c>Enum.HasFlag</c>, <c>(x &amp; f) == f</c>.</summary>
  EnumHasFlag,

  /// <summary><c>E → str[]</c>: .NET's <c>Enum.GetNames</c> of the enum of the argument, whose value is not read.</summary>
  EnumNames,

  /// <summary><c>E → E[]</c>: .NET's <c>Enum.GetValues</c> of the enum of the argument, whose value is not read.</summary>
  EnumValues,

  // The bounded pointers of #1331: docs/reference/pointers.md. A pointer is a region and a byte offset in it.

  /// <summary>
  /// <c>(source) → T*</c>: C#'s <c>fixed (T* p = source)</c>, the pointer to the first element of an array or a
  /// view of <c>T</c>, the whole of it the region; the null pointer for <c>null</c> or no elements.
  /// <c>(source, i) → T*</c>: <c>fixed (T* p = &amp;source[i])</c>, the pointer to element <c>i</c>; traps
  /// <see cref="IrTrap.NullReference"/> for <c>null</c> and <see cref="IrTrap.IndexOutOfRange"/> outside the
  /// elements. Only the initializer of a declaration, whose block the pointer does not outlive.
  /// </summary>
  Pin,

  /// <summary><c>(x) → T*</c>: <c>&amp;x</c> of a local of a number type <c>T</c>, which lives in a region of one element from then on.</summary>
  AddressOf,

  /// <summary><c>(T*, i32) → T*</c>: <c>p + n</c>, <c>n</c> elements of <c>T</c> on; forming any pointer is allowed, only an access is checked.</summary>
  PointerAdd,

  /// <summary><c>(T*, T*) → i64</c>: <c>p - q</c>, the bytes between them divided by the size of <c>T</c>; traps <see cref="IrTrap.InvalidOperation"/> for two regions.</summary>
  PointerDifference,

  /// <summary><c>(T*, T*) → bool</c>: <c>p == q</c>, false for pointers into two regions.</summary>
  PointerEqual,

  /// <summary><c>(T*, T*) → bool</c>: <c>p != q</c>, true for pointers into two regions.</summary>
  PointerNotEqual,

  /// <summary><c>(T*, T*) → bool</c>: <c>p &lt; q</c>; traps <see cref="IrTrap.InvalidOperation"/> for two regions, whose order no target reproduces.</summary>
  PointerLess,

  /// <summary><c>(T*, T*) → bool</c>: <c>p &lt;= q</c>, as <see cref="PointerLess"/>.</summary>
  PointerLessOrEqual,

  /// <summary><c>(T*, T*) → bool</c>: <c>p &gt; q</c>, as <see cref="PointerLess"/>.</summary>
  PointerGreater,

  /// <summary><c>(T*, T*) → bool</c>: <c>p &gt;= q</c>, as <see cref="PointerLess"/>.</summary>
  PointerGreaterOrEqual,

  /// <summary>
  /// <c>(T*) → T</c>: <c>*p</c>, the bytes at the pointer read as a <c>T</c>, the lowest first; traps
  /// <see cref="IrTrap.NullReference"/> for the null pointer and <see cref="IrTrap.IndexOutOfRange"/> for bytes not
  /// wholly in the region.
  /// </summary>
  PointerLoad,

  /// <summary><c>(T*, T) → void</c>: <c>*p = v</c>, the value evaluated first, then checked as <see cref="PointerLoad"/>.</summary>
  PointerStore,

  /// <summary><c>(T*) → U*</c>: <c>(U*)p</c>, the same place read as another type.</summary>
  PointerCast,

  /// <summary>
  /// <c>(i32[], fn(i32, i32) → i32) → void</c>: sorts the indices in place, stably, so that the
  /// comparison of neighbours is never positive (#1329). Which pairs it compares and in which order is
  /// its own: the orderings of LINQ compare keys computed before, and a comparator of JavaScript's
  /// <c>sort</c> has no effect. No target has it natively; the helper library computes it.
  /// </summary>
  StableSort,

  /// <summary>
  /// <c>(i32 start, i32 count) → i32</c>: the count, after the check of <c>Enumerable.Range</c> - a
  /// negative count, or a last number above the largest <c>i32</c>, traps with
  /// <see cref="IrTrap.ArgumentOutOfRange"/> (#1329).
  /// </summary>
  RangeCount,

  /// <summary>
  /// <c>(i64) → u32</c>: the upper 32 bits of a 64-bit integer, its high limb. The low limb is the
  /// conversion to <c>u32</c>. A profile without a 64-bit integer of its own builds every operation on
  /// one of the two limbs (optimization O0075).
  /// </summary>
  HighWord,

  /// <summary><c>(u32 high, u32 low) → i64</c>: the 64-bit integer of two limbs, the inverse of <see cref="HighWord"/> and the conversion to <c>u32</c>.</summary>
  JoinWords,

  /// <summary><c>f → f</c>: the square <c>x * x</c>, rounded once (#198).</summary>
  Square,

  /// <summary><c>f → f</c>: the cube <c>(x * x) * x</c>, rounded twice in that order (#198).</summary>
  Cube,

  /// <summary><c>u → u</c>: the integer square root, the largest <c>r</c> with <c>r * r ≤ x</c>, of an unsigned value (#198).</summary>
  ISqrt,

  /// <summary>The number of one bits above the highest zero bit of an integer, as an <c>i32</c>; the width for all ones, 0 for 0.</summary>
  LeadingOneCount,

  /// <summary>The number of one bits below the lowest zero bit of an integer, as an <c>i32</c>; the width for all ones, 0 for 0.</summary>
  TrailingOneCount,

  /// <summary><c>(a, b)</c>: the complement of the bitwise and, <c>~(a &amp; b)</c>, of two integers of one type.</summary>
  Nand,

  /// <summary><c>(a, b)</c>: the complement of the bitwise or, <c>~(a | b)</c>.</summary>
  Nor,

  /// <summary><c>(a, b)</c>: the bitwise equivalence, the complement of the exclusive or, <c>~(a ^ b)</c>.</summary>
  Xnor,

  /// <summary><c>(a, b)</c>: <c>a &amp; ~b</c>, the second operand complemented - not the first, as x86's <c>ANDN</c> does.</summary>
  AndNot,

  /// <summary><c>(a, b)</c>: <c>a | ~b</c>.</summary>
  OrNot,

  /// <summary><c>(a, b)</c>: the bitwise implication, <c>~a | b</c>.</summary>
  Implies,

  /// <summary><c>(mask, a, b)</c>: each bit of <c>a</c> where the mask has a 1 and of <c>b</c> where it has a 0.</summary>
  BitSelect,

  /// <summary><c>(a, b, c)</c>: each bit set where at least two of the three integers have it set.</summary>
  Majority,

  /// <summary>
  /// <c>(a, b, c, table)</c>: the three-input function of a truth table, the <c>i32</c> 0 to 255: bit
  /// <c>i</c> of the result is bit <c>a_i·4 + b_i·2 + c_i</c> of the table. A constant table outside
  /// that range is refused by the verifier, any other traps with an invalid operation.
  /// </summary>
  TernaryLogic,

  /// <summary>
  /// <c>(value, start, length)</c>: the field of <see cref="ExtractBits"/>, sign-extended from its top
  /// bit, bit <c>length - 1</c>; 0 for a length of 0. A field outside the width traps with an invalid
  /// operation.
  /// </summary>
  ExtractBitsSigned,

  /// <summary>
  /// An integer with the bits of each byte in the opposite order and the bytes in their place: bit
  /// <c>i</c> moves to <c>8·(i / 8) + 7 - i % 8</c>. <see cref="BitReverse"/> is this followed by
  /// <see cref="ByteSwap"/>.
  /// </summary>
  ReverseBitsInBytes,

  /// <summary>
  /// <c>(T value, T mask) → T</c>, every integer type: the bits of the value at the positions of the
  /// ones of the mask, packed to the bottom in their order with zeros above them - <c>PEXT</c> of x86's
  /// BMI2 (#103). The signedness of the type is ignored: both operands are bit patterns.
  /// </summary>
  ParallelBitExtract,

  /// <summary>
  /// <c>(T value, T mask) → T</c>, every integer type: the lowest bits of the value, in their order,
  /// spread to the positions of the ones of the mask, zeros elsewhere - <c>PDEP</c> of x86's BMI2 and the
  /// inverse of <see cref="ParallelBitExtract"/> on the mask (#103).
  /// </summary>
  ParallelBitDeposit,

  /// <summary>
  /// <c>(T table, T indices, i32 group) → T</c>, <c>u64</c>: byte <c>i</c> of the result is 0 where bit 7
  /// of byte <c>i</c> of the indices is set, else byte <c>base + (index mod group)</c> of the table, with
  /// <c>base</c> the first byte of the group of <c>group</c> bytes that holds byte <c>i</c> - <c>PSHUFB</c>
  /// of SSSE3 for the group of 16 bytes (#105). Bytes count from the least significant. A group outside
  /// 8, 16, 32 and 64, or one that does not divide the bytes of the type, traps as an invalid operation.
  /// </summary>
  ByteShuffle,

  /// <summary>
  /// <c>(T a, T b, i32 g) → 2T</c>, <c>u8</c>, <c>u16</c> and <c>u32</c>, the result twice as wide: with group
  /// <c>j</c> of a value its bits <c>j·g</c> to <c>j·g + g − 1</c>, group <c>2j</c> of the result is group
  /// <c>j</c> of <c>a</c> and group <c>2j + 1</c> group <c>j</c> of <c>b</c> - <c>a</c> gives the even,
  /// lower groups (#102). <c>g = 1</c> is the Morton code of two coordinates, <c>g</c> = the width the
  /// concatenation <c>b·2^w + a</c>. A group size that is not a divisor of the width of <c>T</c> traps as
  /// an invalid operation; the contract wants it a constant.
  /// </summary>
  Interleave,

  /// <summary>
  /// <c>(T x, i32 g) → T</c>, <c>u16</c>, <c>u32</c> and <c>u64</c>: the inverse of <see cref="Interleave"/>.
  /// The IR has no tuples, so the two halves come packed into one value of the operand's type: the even
  /// groups of <c>x</c> - the <c>a</c> of <c>Interleave(a, b) = x</c>, the projection <c>Even</c> - in the
  /// lower half, the odd ones - <c>b</c>, <c>Odd</c> - in the upper half (#102). A group size that is not
  /// a divisor of half the width traps as an invalid operation.
  /// </summary>
  Deinterleave,

  /// <summary><c>(T a, T b) → 2T</c>: <see cref="Interleave"/> with groups of 2 bits (#102).</summary>
  PairwiseInterleave,

  /// <summary><c>(T x) → T</c>: <see cref="Deinterleave"/> with groups of 2 bits, the halves packed as there (#102).</summary>
  PairwiseDeinterleave,

  /// <summary>
  /// <c>(T crc, T poly, bool reflected, u8[] data, i32 index, i32 count) → T</c>, every unsigned type:
  /// the register of a cyclic redundancy check of the width of <c>T</c> after the <c>count</c> bytes of
  /// the array from the index on, one bit at a time, with the generator polynomial in its normal form
  /// and without its top bit, for a reflected CRC too (#352). Initial value and final XOR are not part of
  /// it. A span outside the array traps as an index out of range before any byte is read; a polynomial
  /// of 0 traps as an invalid operation.
  /// </summary>
  CrcUpdate,

  /// <summary>
  /// <c>(str subject, str pattern, str flags) → bool</c>: ECMA-262's <c>RegExp.prototype.test</c> of a
  /// regular expression without the flags <c>g</c> and <c>y</c> (#1399) - whether the pattern matches
  /// anywhere in the subject. Pattern and flags are string constants as ECMAScript writes them, within
  /// the subset <see cref="RegexOperations"/> converts.
  /// </summary>
  RegexTest,

  /// <summary>
  /// <c>(f64 | f32, i32 separator) → str</c>: Visual Basic's conversion of a <c>Double</c> or a
  /// <c>Single</c> to text ([MS-VBAL] §5.5.1.2.4, as <c>VarBstrFromR8</c> writes it): 15 (of an
  /// <c>f64</c>) or 7 (of an <c>f32</c>) significant digits of the exact value, a tie to the even digit,
  /// without trailing zeros; scientific notation <c>d.dddE±nn</c> where the exponent is below -4 or not
  /// below the digits; <c>0</c> for both zeros, <c>1.#INF</c>, <c>-1.#INF</c>, <c>-1.#IND</c>; the
  /// separator, a constant code unit, in place of the point (#1565, docs/reference/number-text.md).
  /// </summary>
  FormatVisualBasic,

  /// <summary>
  /// <c>(string&lt;enc&gt;, i32 unit) → integer</c>: the length of an encoded string in the constant
  /// <see cref="Strings.IndexUnit"/>, code units or scalars (#379, docs/reference/encoded-strings.md).
  /// </summary>
  StrLen,

  /// <summary>
  /// <c>(string&lt;enc&gt;, integer index, i32 unit) → unit</c>: the code unit (<c>u8</c>, <c>u16</c> of
  /// UTF-16) or the scalar (<c>u32</c>) at an index in the constant unit; <see cref="IrTrap.IndexOutOfRange"/> outside the string.
  /// </summary>
  StrAt,

  /// <summary>
  /// <c>(string&lt;enc&gt;, integer start, integer length, i32 unit, i32 boundary) → string&lt;enc&gt;</c>: a
  /// range in the constant unit; <see cref="IrTrap.IndexOutOfRange"/> outside the string, and for a cut
  /// inside a scalar what the constant <see cref="Strings.SliceBoundary"/> says.
  /// </summary>
  StrSlice,

  /// <summary><c>(string&lt;enc&gt;, string&lt;enc&gt;) → bool</c>: the same code units in the same order, without normalization.</summary>
  StrEq,

  /// <summary><c>(string&lt;enc&gt;, string&lt;enc&gt;) → i32</c>: -1, 0 or 1 by the first differing code unit, a proper prefix first.</summary>
  StrCmp,

  /// <summary>
  /// <c>(unit[], i32 policy) → string&lt;enc&gt;</c>: a string of the code units of an array, checked as
  /// the constant <see cref="Strings.UnitsPolicy"/> says.
  /// </summary>
  StrFromUnits,

  /// <summary><c>string&lt;enc&gt; → unit[]</c>: a new array of the code units.</summary>
  StrUnits,

  /// <summary><c>integer → string&lt;enc&gt;</c>: the string of one scalar; <see cref="IrTrap.InvalidCast"/> for a value the encoding has no scalar for.</summary>
  StrFromScalar,

  /// <summary><c>(u16 constant, …) → string&lt;enc&gt;</c>: a constant string, one constant argument per code unit.</summary>
  StrLiteral,

  /// <c>(str subject, str pattern, i32 start) → i32[]</c>: the first match from <c>start</c> on of a
  /// regular expression known only when the program runs (#1895), its pattern in the canonical form
  /// <see cref="RegexRuntime"/> describes, which .NET and ECMAScript read alike. The result is the start
  /// and the length of the match and then of each group, -1 and 0 for a group that took part in no
  /// match; an empty array where nothing matches, or where <c>start</c> is past the subject.
  /// </summary>
  RegexExec,

  // The overlays of #375: docs/reference/overlays.md.

  /// <summary>
  /// <c>T → U</c>: the bits of a number or a truth value read as another type of the same storage width
  /// (<see cref="IrOverlays.StorageBits"/>), every bit kept, a NaN's payload included. The destination has
  /// no invalid bit pattern; <see cref="BitCastValidated"/> is the form for one that has.
  /// </summary>
  BitCast,

  /// <summary>
  /// <c>T → U</c>: <see cref="BitCast"/> to a type not every bit pattern is a value of - <c>bool</c>, a
  /// <see cref="IrLogicalType.Bcd"/> byte - which traps <see cref="IrTrap.InvalidCast"/> for a pattern that is none.
  /// </summary>
  BitCastValidated,

  /// <summary>
  /// <c>(T*) → U*</c>: the same place read as another type, as <see cref="PointerCast"/>, checked: it traps
  /// <see cref="IrTrap.InvalidCast"/> unless the place is aligned to the size of <c>U</c> in its region and a
  /// whole <c>U</c> lies in the region from it.
  /// </summary>
  PointerReinterpret,

  /// <summary>
  /// <c>(pointer, offset, width)</c>: the bit field of <c>width</c> bits from bit <c>offset</c> on, counted from
  /// the least significant bit, of the storage unit a pointer to an unsigned integer points at (#377); a signed
  /// result sign-extends the field. The unit is read once. Offset and width are constants that lie within the
  /// unit (PLY0162, PLY0163).
  /// </summary>
  PackedLoad,

  /// <summary>
  /// <c>(pointer, value, offset, width)</c>: the unit a pointer points at with the field replaced by the lowest
  /// <c>width</c> bits of the value, every other bit kept (<c>fit=wrap</c>). The unit is read once and then
  /// written once, so a volatile unit sees one read and one write.
  /// </summary>
  PackedStore,

  /// <summary>
  /// <see cref="PackedStore"/> with <c>fit=trap</c>: a value the field cannot hold exactly - outside 0 to
  /// 2^w-1 for an unsigned value, -2^(w-1) to 2^(w-1)-1 for a signed one - traps with an integer overflow
  /// before the unit is read.
  /// </summary>
  PackedStoreChecked,

  // The streams of #378: docs/reference/streams.md.

  /// <summary><c>span&lt;T&gt; → stream&lt;T, rwsl&gt;</c>, <c>readonly span&lt;T&gt; → stream&lt;T, rsl&gt;</c>: a stream over the elements of a view, from its first on (#378); a write changes the view's elements. The result may state fewer capabilities.</summary>
  StreamOver,

  /// <summary><c>(stream&lt;T, r…&gt;, span&lt;T&gt;) → i64</c>: reads at most as many values as the view has into it and gives how many; 0 only at the end of the data or for an empty view, and may be fewer than asked while data remains.</summary>
  StreamRead,

  /// <summary><c>(stream&lt;T, r…&gt;, span&lt;T&gt;) → void</c>: reads until the view is full; <see cref="IrTrap.InvalidOperation"/> when the data ends first, what was read kept in the view.</summary>
  StreamReadExact,

  /// <summary><c>(stream&lt;T, w…&gt;, span&lt;T&gt; or readonly span&lt;T&gt;) → void</c>: writes every value of the view, or traps having written none.</summary>
  StreamWrite,

  /// <summary><c>(stream&lt;T, s…&gt;, i64) → void</c>: moves the position to a value from the start.</summary>
  StreamSeek,

  /// <summary><c>stream&lt;T, s…&gt; → u64</c>: the position, counted in values from the start.</summary>
  StreamPos,

  /// <summary><c>stream&lt;T, l…&gt; → u64</c>: how many values the stream holds.</summary>
  StreamLen,

  /// <summary><c>stream&lt;T, …&gt; → void</c>: hands what was written on to where the stream writes it.</summary>
  StreamFlush,

  /// <summary><c>stream&lt;T, …&gt; → void</c>: closes the stream; any later operation on it but another close traps with <see cref="IrTrap.InvalidOperation"/>.</summary>
  StreamClose,

  /// <summary><c>stream&lt;T, c&gt; → stream&lt;T, c'&gt;</c>: the same stream as a type with a subset <c>c'</c> of its capabilities.</summary>
  StreamRestrict,

  /// <summary>
  /// <c>(T value, i32 position, i32 width) → u8</c> for <c>T</c> of <c>u32</c> or <c>u64</c>: the limb of
  /// <c>width</c> bits (1 to 8) from bit <c>position</c> on, at the bottom of the byte; bits above the
  /// type read as 0, and a position outside the type or a width outside 1 to 8 gives 0. A profile whose
  /// widest native integer is narrower than the type reads its limbs with it (ADR 0303); it never traps.
  /// </summary>
  Limb,

  /// <summary>
  /// <c>(T value, i32 position, i32 width, u8 limb) → T</c> for <c>T</c> of <c>u32</c> or <c>u64</c>: the
  /// value with its <c>width</c> bits from bit <c>position</c> on replaced by the lowest bits of
  /// <c>limb</c>, the inverse of <see cref="Limb"/>; bits above the type are dropped, and a position
  /// outside the type or a width outside 1 to 8 gives the value unchanged. It never traps.
  /// </summary>
  WithLimb,

  /// <summary>
  /// <c>(str, i32) → u16</c>: the code unit at an index the caller has checked lies in <c>[0, length)</c>
  /// (#1358). Only a helper of the library writes it, right after the check that
  /// <see cref="StrCodeUnitAt"/> makes, so that a target whose own operation does not trap writes the
  /// check once and its operation as it is; <see cref="UncheckedStringOperations"/> says where it may stand.
  /// </summary>
  UnitAtUnchecked,

  /// <summary><c>(str, i32 start, i32 length) → str</c>: the code units of a range the caller has checked lies in the string; the unchecked form of <see cref="StrSubstring"/> (#1358).</summary>
  SubstringUnchecked,

  /// <summary><c>(str, str, i32 from) → i32</c>: the first start at or after a position the caller has checked lies in <c>[0, length]</c>; the unchecked form of <see cref="StrIndexOf"/> (#1358).</summary>
  IndexOfUnchecked,

  // The XML of #2746: docs/reference/xml.md, IrXml.

  /// <summary><c>(str text, i32 options) → xml.document</c>: the text parsed as XML (<see cref="IrXml"/>); a malformed one gives a document that <see cref="XmlFailed"/>.</summary>
  XmlParse,

  /// <summary><c>xml.document → bool</c>: whether the parse of the document failed, which leaves it no node but its root.</summary>
  XmlFailed,

  /// <summary><c>xml.document → xml.node</c>: the document node, the root of the tree.</summary>
  XmlRoot,

  /// <summary><c>xml.node → i32</c>: the kind of a node, the DOM's <c>nodeType</c> (<see cref="IrXml.Element"/> and the others).</summary>
  XmlKind,

  /// <summary><c>xml.node → str</c>: the name of a node, the DOM's <c>nodeName</c>: the qualified name of an element as written, <c>#text</c> and the other names of the kinds without one.</summary>
  XmlName,

  /// <summary><c>xml.node → str</c>: the characters of a text, CDATA section, comment or processing instruction; empty for the other kinds.</summary>
  XmlValue,

  /// <summary><c>xml.node → xml.node?</c>: the parent of a node, none for the document node.</summary>
  XmlParent,

  /// <summary><c>xml.node → i32</c>: how many children a node has.</summary>
  XmlChildCount,

  /// <summary><c>(xml.node, i32 index) → xml.node</c>: a child of a node, in document order; <see cref="IrTrap.IndexOutOfRange"/> outside the children.</summary>
  XmlChild,

  /// <summary><c>xml.node → i32</c>: how many attributes an element has, none for the other kinds.</summary>
  XmlAttributeCount,

  /// <summary><c>(xml.node, i32 index) → str</c>: the qualified name of an attribute as written, in source order; <see cref="IrTrap.IndexOutOfRange"/> outside the attributes.</summary>
  XmlAttributeName,

  /// <summary><c>(xml.node, i32 index) → str</c>: the value of an attribute, normalised; <see cref="IrTrap.IndexOutOfRange"/> outside the attributes.</summary>
  XmlAttributeValue,

  /// <summary>
  /// <c>(str text, i32 charset, i32 options) → xml.document</c>: the text encoded in a charset (<see cref="IrXml.Utf8"/>
  /// to <see cref="IrXml.Ascii"/>) and the bytes parsed as XML reads bytes, by a byte order mark, the first bytes
  /// and the encoding the declaration names; <see cref="IrTrap.ArgumentOutOfRange"/> for another charset.
  /// </summary>
  XmlParseEncoded,

  /// <summary><c>xml.document → str</c>: the encoding a document's bytes declare that the parse does not decode, which fails it; empty for every other document.</summary>
  XmlRefusedEncoding

}

/// <summary>
/// An operation of the base library that has an exact meaning. Its arguments are evaluated left to
/// right; <see cref="IrOperators.Accepts(IrIntrinsicOp, IrType, IReadOnlyList{IrType})"/> says which
/// types it takes.
/// </summary>
/// <param name="Op">The operation.</param>
/// <param name="Type">The type of the result, <see cref="IrType.Void"/> when there is none.</param>
/// <param name="Arguments">The operands.</param>
public sealed record IrIntrinsic(IrIntrinsicOp Op, IrType Type, IReadOnlyList<IrExpr> Arguments) : IrExpr(Type);

/// <summary>A statement: an instruction of the IR.</summary>
public abstract record IrStmt {

  /// <summary>
  /// Where the statement came from, in order; empty when nothing recorded it. A rewrite through
  /// <c>with</c> or <see cref="IrTree.With(IrStmt, IReadOnlyList{IrExpr}, IReadOnlyList{IrBlock})"/>
  /// keeps them, <see cref="IrOrigins"/> carries them to a replacement. They take no part in equality.
  /// </summary>
  public IReadOnlyList<Origin> Origins { get; init; } = [];

  /// <summary>Equality of what the statement means: the kind, without <see cref="Origins"/>.</summary>
  /// <param name="other">The other statement.</param>
  /// <returns>Whether both are of the same kind; each kind adds its own parts.</returns>
  public virtual bool Equals(IrStmt? other) => ReferenceEquals(this, other) || (other is not null && this.EqualityContract == other.EqualityContract);

  /// <summary>The hash of what <see cref="Equals(IrStmt?)"/> compares.</summary>
  /// <returns>The hash.</returns>
  public override int GetHashCode() => EqualityComparer<System.Type>.Default.GetHashCode(this.EqualityContract);

  /// <summary>The parts <see cref="object.ToString"/> shows: none, as <see cref="Origins"/> is left out.</summary>
  /// <param name="builder">The text so far.</param>
  /// <returns>Whether a part was written: never.</returns>
  protected virtual bool PrintMembers(System.Text.StringBuilder builder) => false;

}

/// <summary>A sequence of statements with its own scope for declared locals.</summary>
/// <param name="Statements">The statements, in execution order.</param>
public sealed record IrBlock(IReadOnlyList<IrStmt> Statements) : IrStmt;

/// <summary>The declaration of a local, visible until the enclosing block ends.</summary>
/// <param name="Local">The local declared.</param>
/// <param name="Initializer">Its first value, or <see langword="null"/> when it is assigned later.</param>
public sealed record IrDeclare(IrLocal Local, IrExpr? Initializer) : IrStmt;

/// <summary>An assignment to a parameter or local.</summary>
/// <param name="Local">The variable written.</param>
/// <param name="Value">The value stored.</param>
public sealed record IrAssign(IrLocal Local, IrExpr Value) : IrStmt;

/// <summary>
/// A write to an element of an array or of a writable view. Array, index and value are evaluated in
/// that order, then the index is checked; the write traps when it is outside the array.
/// </summary>
/// <param name="Array">The array or view written.</param>
/// <param name="Index">The zero-based index.</param>
/// <param name="Value">The value stored, of the element type.</param>
public sealed record IrStore(IrExpr Array, IrExpr Index, IrExpr Value) : IrStmt;

/// <summary>
/// A write to a field of a place: of a variable or parameter, of an array element, or of a field of
/// such a place - or to a field of the object a reference names, which every copy of the reference
/// sees; there the value is evaluated before a <c>null</c> reference traps (see <see cref="IrNew"/>),
/// and a read-only field is written only by a constructor of its class through its new object. The target place is evaluated first - for an array element its array and index,
/// which are checked - then the value; the write changes that place alone (see <see cref="IrStructNew"/>).
/// A read-only field is never written this way.
/// </summary>
/// <param name="Target">The place: an <see cref="IrLocalRef"/>, an <see cref="IrArrayLoad"/> or an <see cref="IrFieldLoad"/> of a place.</param>
/// <param name="Field">The field, one of the target type's own.</param>
/// <param name="Value">The value stored, of the field's type.</param>
public sealed record IrFieldStore(IrExpr Target, IrField Field, IrExpr Value) : IrStmt;

/// <summary>An expression evaluated for its effect; the value is dropped.</summary>
/// <param name="Expression">The expression.</param>
public sealed record IrExprStmt(IrExpr Expression) : IrStmt;

/// <summary>Writes a line to standard output after evaluating its text. A null string writes a blank line.</summary>
/// <param name="Value">The string to write, without the target's line terminator.</param>
public sealed record IrWriteLine(IrExpr Value) : IrStmt;

/// <summary>A conditional statement.</summary>
/// <param name="Condition">The truth value deciding the branch.</param>
/// <param name="Then">Executed when the condition holds.</param>
/// <param name="Else">Executed when it does not, or <see langword="null"/>.</param>
public sealed record IrIf(IrExpr Condition, IrBlock Then, IrBlock? Else) : IrStmt;

/// <summary>A loop that tests its condition before every pass.</summary>
/// <param name="Condition">The truth value that keeps the loop running.</param>
/// <param name="Body">The statements of one pass.</param>
public sealed record IrWhile(IrExpr Condition, IrBlock Body) : IrStmt;

/// <summary>A loop that runs its body once before it tests its condition for the first time.</summary>
/// <param name="Body">The statements of one pass; a <see cref="IrContinue"/> goes on to the condition.</param>
/// <param name="Condition">The truth value that keeps the loop running.</param>
public sealed record IrDoWhile(IrBlock Body, IrExpr Condition) : IrStmt;

/// <summary>
/// A loop that tests its condition before every pass and runs a step after every pass - also after a
/// pass that <see cref="IrContinue"/> ended, which is what tells it from an <see cref="IrWhile"/>
/// whose body ends with the step.
/// </summary>
/// <param name="Condition">The truth value that keeps the loop running.</param>
/// <param name="Body">The statements of one pass.</param>
/// <param name="Step">What follows every pass: declarations, assignments, stores into arrays and fields, and expressions only.</param>
public sealed record IrFor(IrExpr Condition, IrBlock Body, IrBlock Step) : IrStmt {

  /// <summary>
  /// The loop variables, declared before the loop, of which every pass has a variable of its own:
  /// before the condition is tested the first time, and again after every pass before the step, each
  /// is replaced by a new variable that starts with the value the old one ended with (ECMA-262
  /// §14.7.4.4, CreatePerIterationEnvironment). A closure made in a pass keeps the variable of that
  /// pass. A JavaScript <c>for (let …)</c> lists its <c>let</c> variables; a C# <c>for</c> and a
  /// JavaScript <c>for (var …)</c> list none, and every pass shares the one variable. Empty by default.
  /// </summary>
  public IReadOnlyList<IrLocal> PerIteration { get; init; } = [];

}

/// <summary>One section of a <see cref="IrSwitch"/>.</summary>
/// <param name="Labels">The constants that select the section, as an <see cref="IrConst"/> carries them.</param>
/// <param name="IsDefault">Whether the section is also selected when no label of the switch matches.</param>
/// <param name="Body">The statements of the section.</param>
public sealed record IrSwitchSection(IReadOnlyList<long> Labels, bool IsDefault, IrBlock Body);

/// <summary>
/// A choice by the value of an integer: the one section runs that carries the value as a label, or the
/// default section when none does, or nothing. There is no fall-through: when the body of a section
/// ends, the switch ends, exactly as when it executes a <see cref="IrBreak"/>.
/// </summary>
/// <param name="Value">The integer that selects the section.</param>
/// <param name="Sections">The sections; a label stands in at most one of them.</param>
public sealed record IrSwitch(IrExpr Value, IReadOnlyList<IrSwitchSection> Sections) : IrStmt;

/// <summary>Leaves the innermost enclosing loop or switch.</summary>
public sealed record IrBreak : IrStmt;

/// <summary>Ends the current pass of the innermost enclosing loop; the step of an <see cref="IrFor"/> still runs.</summary>
public sealed record IrContinue : IrStmt;

/// <summary>Leaves the function.</summary>
/// <param name="Value">The value returned, or <see langword="null"/> in a function returning nothing.</param>
public sealed record IrReturn(IrExpr? Value) : IrStmt;

/// <summary>A function.</summary>
/// <param name="Name">The name, unique in its module.</param>
/// <param name="IsPublic">Whether the function is visible outside the module.</param>
/// <param name="ReturnType">The type returned, or <see cref="IrType.Void"/>.</param>
/// <param name="Parameters">The parameters, in call order.</param>
/// <param name="Locals">Every local the body declares.</param>
/// <param name="Body">The statements of the function.</param>
public sealed record IrFunction(
  string Name,
  bool IsPublic,
  IrType ReturnType,
  IReadOnlyList<IrLocal> Parameters,
  IReadOnlyList<IrLocal> Locals,
  IrBlock Body) {

  /// <summary>
  /// How an optional result that holds none is spelled at the boundary of JavaScript: metadata, which
  /// the JavaScript frontend records from the source and the JavaScript backend writes; inside the
  /// module the result holds none either way.
  /// </summary>
  public IrAbsent Absent { get; init; }

  /// <summary>The generic definition the function is one instantiation of; <see langword="null"/> for a function of its own.</summary>
  public IrGenericOrigin? Origin { get; init; }

  /// <summary>
  /// The function this one is a copy of, specialised to typed parameters for the calls that pass values
  /// of those types (ADR 0300 decision 3); <see langword="null"/> for a function of its own.
  /// </summary>
  public string? SpecialisedFrom { get; init; }

  /// <summary>
  /// The values of the last parameters that a caller in another language may leave out, in the order
  /// of those parameters (#2599, #2601): each a constant of the parameter's type - a number, a truth
  /// value, a string, or none or null - which a parameter left out holds. Every call inside the module
  /// passes them all, so they change nothing the IR computes. A target with optional parameters (C# 4)
  /// writes them as such, any other as overloads that pass the values. Empty for none.
  /// </summary>
  public IReadOnlyList<IrExpr> Defaults { get; init; } = [];

  /// <summary>
  /// The function of the module whose name a target with overloads gives this one (#2601): an overload
  /// that takes fewer parameters, which the source gave defaults that are no constants, and computes
  /// them where it is called. <see langword="null"/> for a function of its own name.
  /// </summary>
  public string? OverloadOf { get; init; }

  /// <summary>Whether the function is async: its result is an <see cref="IrTypeKind.Async"/>, which its body may <see cref="IrAwait"/> in (#1330).</summary>
  public bool IsAsync => this.ReturnType.IsAsync;

}

/// <summary>A module: the functions, constants and globals of one source class, and the types they use.</summary>
/// <param name="Name">The name of the module.</param>
/// <param name="Functions">The functions, in source order.</param>
/// <param name="Constants">The constants, in source order.</param>
public sealed record IrModule(string Name, IReadOnlyList<IrFunction> Functions, IReadOnlyList<IrModuleConst> Constants) {

  /// <summary>A module without constants.</summary>
  /// <param name="name">The name of the module.</param>
  /// <param name="functions">The functions, in source order.</param>
  public IrModule(string name, IReadOnlyList<IrFunction> functions) : this(name, functions, []) { }

  /// <summary>
  /// The types the module declares, in source order. Every declared type a function, a local, a field
  /// or a node of the module names is one of them.
  /// </summary>
  public IReadOnlyList<IrTypeDeclaration> Types { get; init; } = [];

  /// <summary>
  /// The functions legalization copied into the module from the libraries of Polypiler's own code -
  /// the portable floating-point implementations and the helpers: the name each has in the module and
  /// the name of the function in its library, in the order they were copied. A backend emits them as
  /// helpers (<see cref="ImplementationSources.Origin"/>).
  /// </summary>
  public IReadOnlyList<(string Function, string Implementation)> Implementations { get; init; } = [];

  /// <summary>
  /// The functions of the libraries whose code an optimization copied into a function of the module,
  /// by their names in their libraries, each once: the code stays in the output where the function
  /// itself may be gone, so its notices stay too (<see cref="ImplementationSources.Notices"/>).
  /// </summary>
  public IReadOnlyList<string> Inlined { get; init; } = [];

  /// <summary>
  /// The globals of the module, in source order, which is the order they are initialised in. Every
  /// global a function or an initializer names is one of them.
  /// </summary>
  public IReadOnlyList<IrGlobal> Globals { get; init; } = [];

  /// <summary>
  /// The stable names of the known differences between the module and the source it was imported
  /// from, such as <c>cs-invariant-culture</c>, each once, which the header of a generated file names.
  /// </summary>
  public IReadOnlyList<string> Caveats { get; init; } = [];

  /// <summary>
  /// The language whose semantics table types the module's dynamic values (ADR 0300 decision 1), such
  /// as <c>visualbasic</c>; <see langword="null"/> for a module whose variants are typed already, which
  /// the de-dynamicization leaves as it is.
  /// </summary>
  public string? DynamicSemantics { get; init; }

  /// <summary>
  /// The function of the module that runs once when the module is loaded, after every global has its
  /// initial value - the statements at the top level of a JavaScript module, which register what the
  /// module defines (#1365) - or <see langword="null"/> for none. It takes nothing, returns nothing
  /// and is no public function; nothing calls it.
  /// </summary>
  public string? Initializer { get; init; }

  /// <summary>The functions of native libraries the module calls (#1332), in source order; their names are unique among the functions.</summary>
  public IReadOnlyList<IrForeignFunction> ForeignFunctions { get; init; } = [];

  /// <summary>
  /// The functions of a scope the optimizer found: the lambdas, local functions and method groups whose
  /// value never leaves the function they are made in, each with what it captures - those lifted into
  /// functions of the module and those that stay closures of their function - in the order they were
  /// found (<see cref="IrScopeFunction"/>).
  /// </summary>
  public IReadOnlyList<IrScopeFunction> ScopeFunctions { get; init; } = [];

  /// <summary>
  /// The copies of functions the optimizer made for the function values a call passes them, in the
  /// order they were made, each once (<see cref="IrClone"/>); a copy that was inlined everywhere is no
  /// function of the module any more, but stays listed.
  /// </summary>
  public IReadOnlyList<IrClone> Clones { get; init; } = [];

  /// <summary>
  /// The sources the module was made from, which the origins of its nodes name by index. A module
  /// that declares any requires every statement to have an origin or to be marked
  /// <see cref="Synthetic"/> (<see cref="SourceMapDiagnostics.MissingOrigin"/>); empty by default.
  /// </summary>
  public IReadOnlyList<SourceArtifact> Sources { get; init; } = [];

  /// <summary>
  /// Whether the source language allowed reading memory through a type other than the one it was stored as
  /// (#375): <see cref="IrAliasing.Bytes"/> by default; <see cref="IrAliasing.StrictC"/> for C's effective-type
  /// rule, under which the verifier refuses a load or store of a non-character type through a pointer cast from
  /// an incompatible one (<see cref="IrVerifier.OverlayRefused"/>).
  /// </summary>
  public IrAliasing Aliasing { get; init; }

  /// <summary>
  /// The encoding of standard output, standard error and standard input (ADR 0010, amendment of #3977):
  /// <see cref="IrTextEncoding.Utf8"/> by default; <see cref="IrTextEncoding.Latin1"/> for a source language
  /// whose strings are bytes, such as PowerBASIC, whose <c>PRINT CHR$(201)</c> writes the byte <c>C9</c>.
  /// A backend that cannot write the encoding refuses the module where it uses the streams
  /// (<see cref="IrStandardStreams.Refusals"/>).
  /// </summary>
  public IrTextEncoding StandardStreams { get; init; }

  /// <summary>The frozen Arrays the module lets out and the writes that are safe only while they are read-only there (#3753).</summary>
  public IrFrozenBoundary FrozenBoundary { get; init; } = IrFrozenBoundary.None;

  /// <summary>
  /// Whether functions of the module make the one instance of a class where it is first read
  /// (<see cref="IrInstances.ByFunctions"/>), so that <see cref="IrClassType.Instance"/> is a global like
  /// any other and the initializer runs as it stands; <see langword="false"/> as every frontend makes a module.
  /// </summary>
  public bool InstancesByFunctions { get; init; }

}
