using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <content>
/// The helpers of the integers of any size (#3010). <c>math/big</c> has the operations; what it leaves open
/// or has no expression for is here: <c>Int64</c> and <c>Uint64</c> of a value outside their range are
/// undefined, so the low bits are read from the words, which allocates nothing, and a checked conversion
/// asks first; a shift count is unsigned, the IR's a signed one; a conversion of a double is a method of
/// <c>big.Float</c> with two results that panics on a NaN and makes two objects, so one of 63 bits goes through <c>int64</c>, and
/// one that is read for its low bits makes none (#4329); <c>make</c> leaves <c>nil</c> in the elements.
/// </content>
internal static partial class GoHelpers {

  /// <summary>The name of the helper that makes a constant beyond 64 bits from its digits.</summary>
  public const string BigOf = "plyBigOf";

  /// <summary>The name of the helper of <c>x * 2^n</c>, a negative count shifting to the right.</summary>
  public const string BigLeft = "plyBigLsh";

  /// <summary>The name of the helper of the floor of <c>x / 2^n</c>, a negative count shifting to the left.</summary>
  public const string BigRight = "plyBigRsh";

  /// <summary>The name of the helper of <c>x * 2^n</c> modulo 2^64 of a word, a negative count shifting to the right.</summary>
  public const string WordLeft = "plyShl64";

  /// <summary>The name of the helper of the floor of <c>x / 2^n</c> modulo 2^64 of a word, a negative count shifting to the left.</summary>
  public const string WordRight = "plyShr64";

  /// <summary>The name of the helper of an integer modulo 2^64.</summary>
  public const string BigLow = "plyBigLow";

  /// <summary>The name of the helper of the double nearest to an integer, ties to even.</summary>
  public const string BigToFloat = "plyBigToFloat64";

  /// <summary>The name of the helper of a double truncated to an integer.</summary>
  public const string BigFromFloat = "plyBigFromFloat64";

  /// <summary>The name of the helper of a double truncated to an integer, modulo 2^64.</summary>
  public const string FloatLow = "plyFloatLow64";

  /// <summary>The name of the helper of a new array whose elements are zero.</summary>
  public const string NewBigs = "plyNewBigs";

  /// <summary>The name of the helper of the checked conversion to a type of fixed width.</summary>
  public static string BigTo(IrType type) => "plyBigTo" + Title(type);

  /// <summary>The text of a helper of the integers of any size, or <see langword="null"/> for another name.</summary>
  private static string? BigText(string name) => name switch {
    BigOf => Body(name, "digits string", "*big.Int", ["x, _ := new(big.Int).SetString(digits, 0)", "return x"]),
    BigLeft => Body(name, "x *big.Int, n int32", "*big.Int", ["if n < 0 {", "\treturn new(big.Int).Rsh(x, uint(-int64(n)))", "}", "return new(big.Int).Lsh(x, uint(n))"]),
    BigRight => Body(name, "x *big.Int, n int32", "*big.Int", ["if n < 0 {", "\treturn new(big.Int).Lsh(x, uint(-int64(n)))", "}", "return new(big.Int).Rsh(x, uint(n))"]),
    WordLeft => Body(name, "x uint64, n int32", "uint64", ["if n < 0 {", "\treturn x >> uint32(-n)", "}", "return x << uint32(n)"]),
    WordRight => Body(name, "x uint64, n int32", "uint64", ["if n < 0 {", "\treturn x << uint32(-n)", "}", "return x >> uint32(n)"]),
    BigLow => """
      func plyBigLow(x *big.Int) uint64 {
      	var low uint64
      	for i, word := range x.Bits() {
      		if i*bits.UintSize >= 64 {
      			break
      		}
      		low |= uint64(word) << uint(i*bits.UintSize)
      	}
      	if x.Sign() < 0 {
      		return -low
      	}
      	return low
      }
      """,
    BigToFloat => Body(name, "x *big.Int", "float64", ["f, _ := new(big.Float).SetInt(x).Float64()", "return f"]),
    BigFromFloat => Body(name, "x float64", "*big.Int", ["if x > -1<<63 && x < 1<<63 {", "\treturn big.NewInt(int64(x))", "}", "if x-x != 0 {", Panic, "}", "n, _ := big.NewFloat(x).Int(nil)", "return n"]),
    FloatLow => """
      func plyFloatLow64(x float64) uint64 {
      	if x > -1<<63 && x < 1<<63 {
      		return uint64(int64(x))
      	}
      	if x-x != 0 {
      		panic("integer overflow")
      	}
      	word := math.Float64bits(x)
      	low := (word&(1<<52-1) | 1<<52) << (word>>52&2047 - 1075)
      	if x < 0 {
      		return -low
      	}
      	return low
      }
      """,
    NewBigs => Body(name, "n int", "[]*big.Int", ["a := make([]*big.Int, n)", "zero := new(big.Int)", "for i := range a {", "\ta[i] = zero", "}", "return a"]),
    _ => Integers.Where(type => name == BigTo(type)).Select(type => Body(name, "x *big.Int", GoName(type), BigChecked(type))).FirstOrDefault()
  };

  /// <summary>The checked conversion: whether the value has 64 bits first, then the range of a narrower type.</summary>
  private static IEnumerable<string> BigChecked(IrType type) {
    if (type.Representation == IrType.U64)
      return ["if !x.IsUint64() {", Panic, "}", "return x.Uint64()"];

    string[] wide = ["if !x.IsInt64() {", Panic, "}"];
    return type.Representation == IrType.I64 ? [.. wide, "return x.Int64()"] : [.. wide, "v := x.Int64()", .. Range(IrType.I64, type)];
  }

}
