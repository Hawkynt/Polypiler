using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppWordFieldTests;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The low bits a read needs of an integer of any size: a mask or a type behind a shift to the right leaves out what stands
/// above. Every module is run by the interpreter before and after; the C++ is built and run in
/// <c>tests/features/lang/cpp/be-cpp-words.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWordDemandTests {

  /// <summary>The type of the variable <c>x</c>, which holds a number of more than a word or one below zero, in a function that gives <paramref name="read"/>.</summary>
  private static IrType Held(string read, string more = "", string value = "BigInt(n) * 0x9E3779B97F4A7C15F39CC060n - 77n") {
    var module = Same(Script($$"""
      {{more}}
      export function f(n) { const x = {{value}}; {{(read.Contains("return", StringComparison.Ordinal) ? read : $"return String({read});")}} }
      """));
    return Named(module, "f")!.Locals.Single(local => local.Name == "x").Type;
  }

  /// <summary>What a mask or a type cuts has to end at bit 64 at most.</summary>
  [TestCase("(x >> 56n) & 0xFFn", true)]
  [TestCase("(x >> 57n) & 0xFFn", false)]
  [TestCase("(x >> 55n) & 0xFFn", true)]
  [TestCase("0xFFn & (x >> 56n)", true)]
  [TestCase("0xFFn & (x >> 57n)", false)]
  [TestCase("(x >> 1n) & M", false)]
  [TestCase("(x >> 1n) & (M >> 1n)", true)]
  [TestCase("(x >> 0n) & M", true)]
  [TestCase("(x >> 63n) & 1n", true)]
  [TestCase("(x >> 64n) & 1n", false)]
  [TestCase("(x >> 2147483647n) & 0xFFn", false)]
  [TestCase("(x >> 4294967296n) & 0xFFn", false)]
  [TestCase("(x >> 4294967304n) & 0xFFn", false)]
  [TestCase("(x >> 1073741823n) & 0xFFn", false)]
  [TestCase("(x >> 1073741823n >> 1073741823n >> 5n) & 0xFFn", false)]
  [TestCase("BigInt.asUintN(32, x >> 32n)", true)]
  [TestCase("BigInt.asUintN(32, x >> 33n)", false)]
  [TestCase("BigInt.asIntN(8, x >> 56n)", true)]
  [TestCase("BigInt.asIntN(8, x >> 57n)", false)]
  [TestCase("(x >> 8n >> 8n) & 0xFFFFn", true)]
  [TestCase("(x >> 40n >> 9n) & 0xFFFFn", false)]
  [TestCase("(x >> 40n) + 3n & 0xFFn", true)]
  [TestCase("-(x >> 40n) & 0xFFn", true)]
  [TestCase("(~(x >> 40n) ^ x) & 0xFFn", true)]
  [TestCase("((x >> 40n) << 3n) & 0xFFn", true)]
  [TestCase("(n > 2 ? x >> 40n : x >> 8n) & 0xFFn", true)]
  [TestCase("(n > 2 ? x >> 40n : x >> 60n) & 0xFFn", false)]
  [TestCase("(x >> 40n) / 3n & 0xFFn", false)]
  [TestCase("x >> 40n", false)]
  [TestCase("(x >> BigInt(n & 31)) & 0xFFn", true)]
  [TestCase("(x >> BigInt(n)) & 0xFFn", false)]
  [TestCase("(x >> 8n) & (x >> 16n) & 0xFFn", true)]
  public void AShiftedNumber_IsAWordWhereTheBitsReadAreInIt(string read, bool isWord)
    => Assert.That(Held(read), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt), read);

  /// <summary>The side of a mask that bounds the other one is not cut itself: a bit above could come through where both have one.</summary>
  [TestCase("((x >> 8n) & 0xFFn) & ((y >> 8n) & 0xFFFFn)")]
  [TestCase("(y & 0xFFFFn) & ((x >> 40n) & 0xFFFFFFn)")]
  [TestCase("(((x >> 40n) & 0xFFFFFFn) & ((y >> 56n) & 0xFFn)) >> 3n")]
  public void AMaskOfMasks_KeepsItsValue(string read)
    => Assert.That(Held(read, value: "BigInt(n) * 0x9E3779B97F4A7C15F39CC060n - 77n, y = BigInt(n) * -0x7FFFFFFF7FFFFFFF7FFFFFFFn"), Is.EqualTo(IrType.U64));

  /// <summary>The bytes of a word, written one after another: the count is that of a loop that ends at a variable.</summary>
  [TestCase("const end = Math.min(8, n);", "end", "56 - j * 8", true)]
  [TestCase("const end = Math.min(9, n);", "end", "64 - j * 8", false)]
  [TestCase("let end = Math.min(8, n); if (n > 5) end = 3;", "end", "56 - j * 8", true)]
  [TestCase("let end = Math.min(8, n); if (n > 5) end = n;", "end", "j * 8", false)]
  [TestCase("let end = Math.min(8, n); end++;", "end", "j * 8", false)]
  [TestCase("const most = 8; const end = Math.min(most, n);", "end", "j * 8", true)]
  [TestCase("const end = Math.max(8, n);", "end", "j * 8", false)]
  [TestCase("", "n", "j * 8", false)]
  public void ACountOfALoop_IsBoundByTheVariableItEndsAt(string end, string name, string count, bool isWord)
    => Assert.That(Held($"let s = 0; {end} for (let j = 0; j < {name}; ++j) s = (s * 31 + Number((x >> BigInt({count})) & 0xFFn)) | 0; return String(s);"), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>A parameter that every call gives a constant is one of these numbers.</summary>
  [TestCase("byte(x, 0) + byte(x, 7)", "", true)]
  [TestCase("byte(x, 0) + byte(x, 8)", "", false)]
  [TestCase("byte(x, 0) + byte(x, n & 7)", "", false)]
  [TestCase("byte(x, 0) + byte(x, 7)", "i = i + 1;", false)]
  public void AParameter_IsOfTheConstantsItIsGiven(string read, string first, bool isWord)
    => Assert.That(Held(read, $$"""
      /** @param {bigint} v @param {int32} i @returns {number} */
      function byte(v, i) { {{first}} let s = 0; for (let k = 0; k < 3; ++k) s = s * 7 + Number((v >> BigInt(i * 8)) & 0xFFn); return s; }
      """), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>A mask that is computed of constants is the number it is.</summary>
  [TestCase("(1n << 64n) - 1n", true)]
  [TestCase("(1n << 63n) + 5n", true)]
  [TestCase("(1n << 65n) - 1n", false)]
  [TestCase("1n - (1n << 3n)", false)]
  public void AMaskOfConstants_IsANumber(string mask, bool isWord)
    => Assert.That(Held("x & W", $"const W = {mask};"), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary><c>2^n - 1</c> has the bits of the largest <c>n</c>.</summary>
  [TestCase("x & ((1n << BigInt(n & 63)) - 1n)", true)]
  [TestCase("x & ((1n << BigInt(n)) - 1n)", false)]
  [TestCase("x & ((1n << BigInt(n & 63)) - 2n)", false)]
  [TestCase("x & ((3n << BigInt(n & 63)) - 1n)", false)]
  public void AMaskOfACount_HasItsBits(string read, bool isWord)
    => Assert.That(Held(read), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>The state of SHA-512: given numbers from a table others see, stepped in words and read byte by byte.</summary>
  [Test]
  public void TheStateOfAHash_IsOfWords() {
    var module = Same(Script("""
      class Hash {
        constructor() { /** @type {bigint[]} */ this.START = [0x6a09e667f3bcc908n, 0xbb67ae8584caa73bn]; /** @type {bigint[]} */ this._h = null; }
        /** @param {int32} n */ _init(n) { this._h = this.START.slice(); this._h[0] = (this._h[0] + BigInt(n >>> 0)) & M; this._h[1] = this._h[1] ^ this._h[0]; }
        /** @param {int32} size @returns {string} */ _final(size) {
          let text = ''; let written = 0;
          for (let i = 0; i < 2 && written < size; ++i) {
            const value = this._h[i]; const bytes = Math.min(8, size - written);
            for (let j = 0; j < bytes; ++j) text += Number((value >> BigInt((7 - j) * 8)) & 0xFFn) + ' ';
            written += bytes;
          }
          return text;
        }
      }
      export function f(n) { const h = new Hash(); h._init(n | 0); return h._final(n % 17); }
      """));
    Assert.That(Field(module, "_h").Element, Is.EqualTo(IrType.U64));
  }

  /// <summary>A counter that only goes up is never below its start, whatever its loop ends at, so a remainder of it is a count (#4815).</summary>
  [TestCase("for (let i = 0; i < n; ++i) s = s * 31 + Number((x >> BigInt((i % 8) * 8)) & 0xFFn) | 0;", true)]
  [TestCase("for (let i = 0; i < n; i += 3) { const at = i % 8; s = s * 31 + Number((x >> BigInt(at * 8)) & 0xFFn) | 0; }", true)]
  [TestCase("for (let i = 0; i < n; ++i) { const at = (i % 8) * 8; s = s * 31 + Number((x >> BigInt(at)) & 0xFFn) | 0; }", true)]
  [TestCase("for (let i = 0; i < n; ++i) { const at = i % 9; s = s * 31 + Number((x >> BigInt(at * 8)) & 0xFFn) | 0; }", false)]
  [TestCase("for (let i = 0; i < n; ++i) { let at = i % 8; if (i > 5) at = i; s = s * 31 + Number((x >> BigInt(at)) & 0xFFn) | 0; }", false)]
  [TestCase("for (let i = 0; i < n; ++i) { if (i > 300) i = 5; s = s * 31 + Number((x >> BigInt((i % 8) * 8)) & 0xFFn) | 0; }", false)]
  [TestCase("let at = 0; for (let i = 0; i < 4; ++i) { at = i; } for (let i = 0; i < n; ++i) s = s * 31 + Number((x >> BigInt(at + i)) & 0xFFn) | 0;", false)]
  public void ARemainderOfACounter_IsACount(string loop, bool isWord)
    => Assert.That(Held($"let s = 0; {loop} return String(s);"), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>A loop that takes the low bits of a number and moves the next ones down reads no more than its passes move (#4815).</summary>
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", true)]
  [TestCase("let w = x; for (let j = 7; j >= 0; --j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", true)]
  [TestCase("let w = x; for (let j = 0; j < 8 && j < n; ++j) { if (j === 5) continue; s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", true)]
  [TestCase("let w = x; for (let j = 0; j < 16; ++j) { s = s * 31 + Number(w & 15n) | 0; w = w >> 4n; }", true)]
  [TestCase("for (let i = 0; i < n; ++i) { let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; } }", true)]
  [TestCase("for (let i = 0; i < 3; ++i) { let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; } }", true)]
  [TestCase("let w = x; for (let j = 0; j < 7; ++j) { s = s * 31 + Number((w >> 8n) & 0xFFn) | 0; w = w >> 8n; }", true)]
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number((w >> 1n) & 0xFFn) | 0; w = w >> 8n; }", false)]
  [TestCase("let w = x; for (let j = 0; j < 9; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", false)]
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0x1FFn) | 0; w = w >> 8n; }", false)]
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { w = w >> 8n; s = s * 31 + Number(w & 0xFFn) | 0; }", false)]
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; } s = s + Number(w & 1n) | 0;", false)]
  [TestCase("let w = x; for (let j = 0; j < 4; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; if (n > 5) w = w >> 9n; }", false)]
  [TestCase("let w = x; for (let j = 0; j < n; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", false)]
  [TestCase("let w = x; for (let i = 0; i < 2; ++i) for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> 8n; }", false)]
  [TestCase("let w = x; for (let j = 0; j < 8; ++j) { s = s * 31 + Number(w & 0xFFn) | 0; w = w >> BigInt(n); }", false)]
  public void ALoopThatTakesANumberApart_ReadsAWord(string loop, bool isWord)
    => Assert.That(Held($"let s = 0; {loop} return String(s);"), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

  /// <summary>One loop may take several numbers apart, each by its own count.</summary>
  [TestCase(8, IrTypeKind.U64)]
  [TestCase(9, IrTypeKind.BigInt)]
  public void OneLoop_TakesSeveralNumbersApart(int passes, IrTypeKind first) {
    var words = Same(Script($$"""export function f(n) { const z = BigInt(n) * 0x9E3779B97F4A7C15F39CC060n - 77n; let x = z * 3n, y = z * z - 5n; let s = 0; for (let j = 0; j < {{passes}}; ++j) { s = s * 31 + Number((x & 0xFFn) + (y & 3n)) | 0; x = x >> 8n; y = y >> 2n; } return String(s); }"""));
    Assert.That(Named(words, "f")!.Locals.Where(local => local.Name is "x" or "y").Select(local => local.Type.Kind), Is.EqualTo(new[] { first, IrTypeKind.U64 }));
  }

  /// <summary>A parameter is taken apart as well where the loop runs once for each call.</summary>
  [TestCase("for (let j = 0; j < 8; ++j) { s = s * 31 + Number(v & 0xFFn) | 0; v = v >> 8n; }", true)]
  [TestCase("for (let i = 0; i < 2; ++i) { for (let j = 0; j < 8; ++j) { s = s * 31 + Number(v & 0xFFn) | 0; v = v >> 8n; } }", false)]
  public void AParameter_IsTakenApart(string loop, bool isWord)
    => Assert.That(Held("String(g(x))", $"/** @param {{bigint}} v @returns {{int32}} */ function g(v) {{ let s = 0; {loop} return s; }}"), Is.EqualTo(isWord ? IrType.U64 : IrType.BigInt));

}
