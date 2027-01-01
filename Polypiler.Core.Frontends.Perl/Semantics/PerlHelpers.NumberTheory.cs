using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Semantics;

/// <summary>
/// The functions of ntheory (Math::Prime::Util) that scripts import most (#1966), over the 64-bit
/// signed integers. ntheory itself is the oracle (rung 2): perl 5.42 with Math::Prime::Util 0.75 gives
/// every value and message the tests expect; its code is not used. The algorithms are the textbook
/// ones (rung 3): trial division by the primes to 37, then Miller-Rabin - with the bases 2, 7 and 61
/// below 2^32 (Jaeschke) and the seven bases of Jim Sinclair above, which leave no strong pseudoprime
/// below 2^64 - a sieve of Eratosthenes for the primes to 2^24 and trial division with a primality test
/// of what is left for the factors.
/// </summary>
public static partial class PerlHelpers {

  /// <summary><c>(variant, bool nonNegative) → i64</c>: an argument as ntheory reads one, or its message.</summary>
  public const string NumberTheoryInteger = "PlyPlNtInt";

  /// <summary><c>i64 → i32</c>: <c>is_prime</c>, 2 for a prime and 0 otherwise.</summary>
  public const string IsPrime = "PlyPlNtIsPrime";

  /// <summary><c>(i64 low, i64 high) → list&lt;i64&gt;</c>: <c>primes</c>, the primes from low to high.</summary>
  public const string Primes = "PlyPlNtPrimes";

  /// <summary><c>i64 → list&lt;i64&gt;</c>: <c>factor</c>, the prime factors with multiplicity, ascending.</summary>
  public const string Factor = "PlyPlNtFactor";

  /// <summary><c>i64 → list&lt;i64&gt;</c>: <c>divisors</c>, ascending.</summary>
  public const string Divisors = "PlyPlNtDivisors";

  /// <summary><c>i64 → i64</c>: <c>divisor_sum</c>; a sum beyond the 64-bit integers overflows.</summary>
  public const string DivisorSum = "PlyPlNtSigma";

  private const string MultiplyModulo = "PlyPlNtMulMod";

  private const string PowerModulo = "PlyPlNtPowMod";

  private const string Witness = "PlyPlNtWitness";

  /// <summary>The largest end the sieve of <c>primes</c> takes; past it every number is tested.</summary>
  private const long SieveLimit = 1L << 34;

  /// <summary>The numbers <c>primes</c> sieves at once.</summary>
  private const long SegmentLength = 1 << 16;

  private static readonly IrType Longs = IrType.List(IrType.I64);

  private static IEnumerable<IrFunction> BuildNumberTheory() => [
    BuildNumberTheoryInteger(), BuildMultiplyModulo(), BuildPowerModulo(), BuildWitness(), BuildIsPrime(), BuildPrimes(), BuildFactor(),
    BuildDivisors(), BuildDivisorSum()
  ];

  private static IrStmt Die(params IrExpr[] message)
    => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1),
      [message.Length == 1 ? message[0] : Cat(message)]));

  private static IrExpr NewLongs() => new IrCollection(IrCollectionOp.ListNew, Longs, []);

  private static IrStmt Append(IrLocal list, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Use(list), value]));

  private static IrExpr At(IrLocal list, IrExpr index) => new IrCollection(IrCollectionOp.ListGet, IrType.I64, [Use(list), index]);

  private static IrExpr Count(IrLocal list) => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Use(list)]);

  /// <summary>
  /// An argument: <c>undef</c> dies, an IV is taken as it is, anything else by its text, which must be
  /// a sign and decimal digits - so a float is an integer where its text is one; a negative integer dies
  /// where the function takes none (minus zero is zero), an integer beyond the signed 64 bits, which
  /// ntheory takes as a Math::BigInt, is refused unless it is negative where any integer will do.
  /// </summary>
  private static IrFunction BuildNumberTheoryInteger() {
    var (v, nonNegative) = (Local("v", IrType.Variant), Local("nonNegative", IrType.Bool));
    var (t, n, text, length, at, want, number) = (Local("t", IrType.I32), Local("n", IrType.I64), Local("text", IrType.String), Local("length", IrType.I32),
      Local("at", IrType.I32), Local("want", IrType.String), Local("number", IrType.Variant));
    var negative = Eq(CodeUnit(text, I32(0)), I32('-'));
    return Function(NumberTheoryInteger, IrType.I64, [v, nonNegative],
      Declare(t, TagOf(Use(v))),
      If(Is(t, IrVariantTag.Undefined), Die(Text("Parameter must be defined"))),
      Declare(want, new IrConditional(Use(nonNegative), Text("a non-negative integer"), Text("an integer"))),
      If(Any(Is(t, IrVariantTag.I32), Is(t, IrVariantTag.I64)),
        Declare(n, Call(IntegerValue, IrType.I64, Use(v))),
        If(Both(Use(nonNegative), Lt(Use(n), I64(0))), Die(Text("Parameter '"), Call(ToString, IrType.String, Use(v)), Text("' must be "), Use(want))),
        Return(Use(n))),
      Declare(text, Call(ToString, IrType.String, Use(v))),
      Declare(length, Length(Use(text))),
      If(Eq(Use(length), I32(0)), Die(Text("Parameter must be "), Use(want))),
      Declare(at, new IrConditional(Any(Eq(CodeUnit(text, I32(0)), I32('+')), negative), I32(1), I32(0))),
      If(Eq(Use(at), Use(length)), Die(Text("Parameter '"), Use(text), Text("' must be "), Use(want))),
      While(Lt(Use(at), Use(length)),
        If(Not(IsDigit(CodeUnit(text, Use(at)))), Die(Text("Parameter '"), Use(text), Text("' must be "), Use(want))),
        Increment(at)),
      If(Both(Use(nonNegative), negative),
        Assign(at, I32(1)),
        While(Lt(Use(at), Use(length)),
          If(Ne(CodeUnit(text, Use(at)), I32('0')), Die(Text("Parameter '"), Use(text), Text("' must be "), Use(want))),
          Increment(at)),
        Return(I64(0))),
      Declare(number, Call(ToNumber, IrType.Variant, Use(v))),
      If(Eq(TagOf(Use(number)), I32((int)IrVariantTag.I64)), Return(Payload(number, IrVariantTag.I64))),
      If(negative, Return(I64(long.MinValue))),
      Die(Text("Parameter '"), Use(text), Text("' is beyond the signed 64-bit integers")));
  }

  /// <summary>
  /// <c>(u64 a, u64 b, u64 m) → u64</c>: <c>a * b mod m</c> for <c>a, b &lt; m &lt; 2^63</c>; the product
  /// directly below 2^32, else by doubling and adding, whose sums stay below 2^64.
  /// </summary>
  private static IrFunction BuildMultiplyModulo() {
    var (a, b, m, r) = (Local("a", IrType.U64), Local("b", IrType.U64), Local("m", IrType.U64), Local("r", IrType.U64));
    return Function(MultiplyModulo, IrType.U64, [a, b, m],
      If(Le(Use(m), U64(uint.MaxValue)), Return(Rem(Times(Use(a), Use(b)), Use(m)))),
      Declare(r, U64(0)),
      While(Gt(Use(b), U64(0)),
        If(Ne(BitAnd(Use(b), U64(1)), U64(0)), Assign(r, Rem(Plus(Use(r), Use(a)), Use(m)))),
        Assign(a, Rem(Plus(Use(a), Use(a)), Use(m))),
        Assign(b, Over(Use(b), U64(2)))),
      Return(Use(r)));
  }

  /// <summary><c>(u64 b, u64 e, u64 m) → u64</c>: <c>b^e mod m</c> by squaring, for <c>1 &lt; m &lt; 2^63</c>.</summary>
  private static IrFunction BuildPowerModulo() {
    var (b, e, m, r) = (Local("b", IrType.U64), Local("e", IrType.U64), Local("m", IrType.U64), Local("r", IrType.U64));
    return Function(PowerModulo, IrType.U64, [b, e, m],
      Declare(r, U64(1)),
      Assign(b, Rem(Use(b), Use(m))),
      While(Gt(Use(e), U64(0)),
        If(Ne(BitAnd(Use(e), U64(1)), U64(0)), Assign(r, Call(MultiplyModulo, IrType.U64, Use(r), Use(b), Use(m)))),
        Assign(b, Call(MultiplyModulo, IrType.U64, Use(b), Use(b), Use(m))),
        Assign(e, Over(Use(e), U64(2)))),
      Return(Use(r)));
  }

  /// <summary><c>(u64 n, u64 d, i32 s, u64 a) → bool</c>: whether the base <c>a</c> proves the odd <c>n = d·2^s + 1</c> composite.</summary>
  private static IrFunction BuildWitness() {
    var (n, d, s, a, x, r) = (Local("n", IrType.U64), Local("d", IrType.U64), Local("s", IrType.I32), Local("a", IrType.U64), Local("x", IrType.U64),
      Local("r", IrType.I32));
    var last = Minus(Use(n), U64(1));
    return Function(Witness, IrType.Bool, [n, d, s, a],
      Declare(x, Call(PowerModulo, IrType.U64, Use(a), Use(d), Use(n))),
      If(Any(Eq(Use(x), U64(1)), Eq(Use(x), last)), Return(Bool(false))),
      Declare(r, I32(1)),
      While(Lt(Use(r), Use(s)),
        Assign(x, Call(MultiplyModulo, IrType.U64, Use(x), Use(x), Use(n))),
        If(Eq(Use(x), last), Return(Bool(false))),
        Increment(r)),
      Return(Bool(true)));
  }

  private static readonly long[] _trialPrimes = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37];

  private static readonly long[] _smallBases = [2, 7, 61];

  private static readonly long[] _largeBases = [2, 325, 9375, 28178, 450775, 9780504, 1795265022];

  /// <summary><c>is_prime</c>: 0 below 2, the primes to 37 and their multiples by division, a number below 41² prime, then Miller-Rabin.</summary>
  private static IrFunction BuildIsPrime() {
    var (n, u, d, s) = (Local("n", IrType.I64), Local("u", IrType.U64), Local("d", IrType.U64), Local("s", IrType.I32));
    IrExpr Composite(long[] bases) => Any([.. bases.Select(a => Call(Witness, IrType.Bool, Use(u), Use(d), Use(s), U64((ulong)a)))]);
    return Function(IsPrime, IrType.I32, [n], [
      If(Lt(Use(n), I64(2)), Return(I32(0))),
      .. _trialPrimes.Select(p => If(Eq(Rem(Use(n), I64(p)), I64(0)), Return(new IrConditional(Eq(Use(n), I64(p)), I32(2), I32(0))))),
      If(Lt(Use(n), I64(41 * 41)), Return(I32(2))),
      Declare(u, Unsigned(Use(n))),
      Declare(d, Minus(Use(u), U64(1))),
      Declare(s, I32(0)),
      While(Eq(Rem(Use(d), U64(2)), U64(0)), Assign(d, Over(Use(d), U64(2))), Increment(s)),
      If(Lt(Use(u), U64(1UL << 32)), Return(new IrConditional(Composite(_smallBases), I32(0), I32(2)))),
      Return(new IrConditional(Composite(_largeBases), I32(0), I32(2)))]);
  }

  /// <summary>
  /// <c>primes</c>: where the end is at most 2^34, a sieve of the primes to its square root, then the
  /// range sieved by them in segments of 2^16 numbers; past it every number of the range tested.
  /// </summary>
  private static IrFunction BuildPrimes() {
    var (low, high, list, root, small, bases, i, j, from, to, segment, p, at, n) = (Local("low", IrType.I64), Local("high", IrType.I64),
      Local("list", Longs), Local("root", IrType.I32), Local("small", IrType.Array(IrType.I32)), Local("bases", Longs), Local("i", IrType.I32),
      Local("j", IrType.I32), Local("from", IrType.I64), Local("to", IrType.I64), Local("segment", IrType.Array(IrType.I32)), Local("p", IrType.I64),
      Local("at", IrType.I64), Local("n", IrType.I64));
    IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value, IrConversion.Wrap);
    IrExpr Narrow(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Wrap);
    IrExpr Square(IrExpr value) => Times(Wide(value), Wide(value));
    IrExpr Larger(IrExpr left, IrExpr right) => new IrConditional(Gt(left, right), left, right);
    return Function(Primes, Longs, [low, high],
      Declare(list, NewLongs()),
      If(Lt(Use(low), I64(2)), Assign(low, I64(2))),
      If(Gt(Use(low), Use(high)), Return(Use(list))),
      If(Le(Use(high), I64(SieveLimit)),
        Declare(root, Narrow(Truncated(IrType.I64, Intrinsic(IrIntrinsicOp.Sqrt, IrType.F64, Real(Use(high)))))),
        While(Gt(Square(Use(root)), Use(high)), Assign(root, Minus(Use(root), I32(1)))),
        While(Le(Square(Plus(Use(root), I32(1))), Use(high)), Increment(root)),
        Declare(small, new IrNewArray(IrType.Array(IrType.I32), Plus(Use(root), I32(1)))),
        Declare(bases, NewLongs()),
        Declare(i, I32(2)),
        While(Le(Use(i), Use(root)),
          If(Eq(new IrArrayLoad(Use(small), Use(i)), I32(0)),
            Append(bases, Wide(Use(i))),
            If(Le(Use(i), Over(Use(root), Use(i))),
              Declare(j, Times(Use(i), Use(i))),
              While(Le(Use(j), Use(root)), new IrStore(Use(small), Use(j), I32(1)), Assign(j, Plus(Use(j), Use(i)))))),
          Increment(i)),
        Declare(from, Use(low)),
        While(Bool(true),
          Declare(to, new IrConditional(Lt(Minus(Use(high), Use(from)), I64(SegmentLength)), Use(high), Plus(Use(from), I64(SegmentLength - 1)))),
          Declare(segment, new IrNewArray(IrType.Array(IrType.I32), Plus(Narrow(Minus(Use(to), Use(from))), I32(1)))),
          Assign(i, I32(0)),
          While(Lt(Use(i), Count(bases)),
            Declare(p, At(bases, Use(i))),
            Declare(at, Larger(Times(Use(p), Use(p)), Times(Over(Plus(Use(from), Minus(Use(p), I64(1))), Use(p)), Use(p)))),
            While(Le(Use(at), Use(to)), new IrStore(Use(segment), Narrow(Minus(Use(at), Use(from))), I32(1)), Assign(at, Plus(Use(at), Use(p)))),
            Increment(i)),
          Declare(n, Use(from)),
          While(Le(Use(n), Use(to)),
            If(Eq(new IrArrayLoad(Use(segment), Narrow(Minus(Use(n), Use(from)))), I32(0)), Append(list, Use(n))),
            Assign(n, Plus(Use(n), I64(1)))),
          If(Eq(Use(to), Use(high)), new IrBreak()),
          Assign(from, Plus(Use(to), I64(1)))),
        Return(Use(list))),
      Declare(n, Use(low)),
      While(Bool(true),
        If(Eq(Call(IsPrime, IrType.I32, Use(n)), I32(2)), Append(list, Use(n))),
        If(Eq(Use(n), Use(high)), new IrBreak()),
        Assign(n, Plus(Use(n), I64(1)))),
      Return(Use(list)));
  }

  /// <summary><c>factor</c>: <c>(0)</c> for 0; the twos, then odd trial divisors until what is left is 1 or prime.</summary>
  private static IrFunction BuildFactor() {
    var (n, list, m, f, prime) = (Local("n", IrType.I64), Local("list", Longs), Local("m", IrType.I64), Local("f", IrType.I64), Local("prime", IrType.Bool));
    IrExpr IsPrimeNow() => Eq(Call(IsPrime, IrType.I32, Use(m)), I32(2));
    return Function(Factor, Longs, [n],
      Declare(list, NewLongs()),
      If(Eq(Use(n), I64(0)), Append(list, I64(0)), Return(Use(list))),
      Declare(m, Use(n)),
      While(Eq(Rem(Use(m), I64(2)), I64(0)), Append(list, I64(2)), Assign(m, Over(Use(m), I64(2)))),
      Declare(f, I64(3)),
      Declare(prime, IsPrimeNow()),
      While(Both(Not(Use(prime)), Le(Use(f), Over(Use(m), Use(f)))),
        new IrIf(Eq(Rem(Use(m), Use(f)), I64(0)),
          new IrBlock([Append(list, Use(f)), Assign(m, Over(Use(m), Use(f))), Assign(prime, IsPrimeNow())]),
          new IrBlock([Assign(f, Plus(Use(f), I64(2)))]))),
      If(Gt(Use(m), I64(1)), Append(list, Use(m))),
      Return(Use(list)));
  }

  /// <summary><c>divisors</c>: <c>()</c> for 0; the products of the powers of the prime factors, sorted by insertion.</summary>
  private static IrFunction BuildDivisors() {
    var (n, list, factors, count, i, p, e, size, power, k, j, key) = (Local("n", IrType.I64), Local("list", Longs), Local("factors", Longs),
      Local("count", IrType.I32), Local("i", IrType.I32), Local("p", IrType.I64), Local("e", IrType.I32), Local("size", IrType.I32),
      Local("power", IrType.I64), Local("k", IrType.I32), Local("j", IrType.I32), Local("key", IrType.I64));
    return Function(Divisors, Longs, [n],
      Declare(list, NewLongs()),
      If(Eq(Use(n), I64(0)), Return(Use(list))),
      Append(list, I64(1)),
      Declare(factors, Call(Factor, Longs, Use(n))),
      Declare(count, Count(factors)),
      Declare(i, I32(0)),
      Declare(p, I64(0)),
      Declare(e, I32(0)),
      Declare(size, I32(0)),
      Declare(power, I64(0)),
      Declare(k, I32(0)),
      Declare(j, I32(0)),
      While(Lt(Use(i), Use(count)),
        Assign(p, At(factors, Use(i))),
        Assign(e, I32(0)),
        While(Both(Lt(Use(i), Use(count)), Eq(At(factors, Use(i)), Use(p))), Increment(e), Increment(i)),
        Assign(size, Count(list)),
        Assign(power, I64(1)),
        Assign(k, I32(0)),
        While(Lt(Use(k), Use(e)),
          Assign(power, Times(Use(power), Use(p))),
          Assign(j, I32(0)),
          While(Lt(Use(j), Use(size)), Append(list, Times(At(list, Use(j)), Use(power))), Increment(j)),
          Increment(k))),
      Declare(key, I64(0)),
      Assign(i, I32(1)),
      While(Lt(Use(i), Count(list)),
        Assign(key, At(list, Use(i))),
        Assign(j, Minus(Use(i), I32(1))),
        While(Both(Ge(Use(j), I32(0)), Gt(At(list, Use(j)), Use(key))),
          new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [Use(list), Plus(Use(j), I32(1)), At(list, Use(j))])),
          Assign(j, Minus(Use(j), I32(1)))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [Use(list), Plus(Use(j), I32(1)), Use(key)])),
        Increment(i)),
      Return(Use(list)));
  }

  /// <summary><c>divisor_sum</c>: the sum of the divisors, added with a check for overflow.</summary>
  private static IrFunction BuildDivisorSum() {
    var (n, list, sum, i) = (Local("n", IrType.I64), Local("list", Longs), Local("sum", IrType.I64), Local("i", IrType.I32));
    return Function(DivisorSum, IrType.I64, [n],
      Declare(list, Call(Divisors, Longs, Use(n))),
      Declare(sum, I64(0)),
      Declare(i, I32(0)),
      While(Lt(Use(i), Count(list)), Assign(sum, new IrBinary(IrBinaryOp.AddChecked, Use(sum), At(list, Use(i)))), Increment(i)),
      Return(Use(sum)));
  }

}
