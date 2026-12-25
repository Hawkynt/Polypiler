using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The identity of two arrays (#3001), in JavaScript: one array in two variables, two arrays with
/// equal elements, arrays without elements, which Go gives no address of their own, and <c>null</c>.
/// </summary>
internal static class GoArrayIdentityCases {

  /// <summary>The JavaScript source.</summary>
  public const string Script = """
    /** @param {number} n @returns {string} */
    export function made(n) {
      const size = n | 0;
      const a = new Int32Array(size);
      const b = new Int32Array(size);
      const c = a;
      return (a === b) + " " + (a === c) + " " + (a !== b) + " " + (b !== c);
    }

    /** @param {number} n @returns {number} */
    export function sorted(n) {
      const size = n | 0;
      const leaves = new Int32Array(size);
      for (let i = 0; i < size; ++i) leaves[i] = (i * 7 + 3) % 10;
      let src = leaves;
      let dst = new Int32Array(size);
      let rounds = 0;
      for (let width = 1; width < size; width *= 2) {
        for (let lo = 0; lo < size; lo += 2 * width) {
          const mid = Math.min(lo + width, size);
          const hi = Math.min(lo + 2 * width, size);
          let a = lo;
          let b = mid;
          for (let k = lo; k < hi; ++k) dst[k] = a < mid && (b >= hi || src[a] <= src[b]) ? src[a++] : src[b++];
        }
        const swap = src;
        src = dst;
        dst = swap;
        ++rounds;
      }
      if (src !== leaves) for (let i = 0; i < size; ++i) leaves[i] = src[i];
      let digits = src === leaves ? 1 : 2;
      for (let i = 0; i < size; ++i) digits = digits * 10 + leaves[i];
      return digits;
    }

    /** @param {number} n @returns {string} */
    export function copied(n) {
      const a = new Uint8Array(n | 0);
      const b = a.slice();
      const c = new Float64Array(n | 0);
      const d = c.slice(0);
      const e = d;
      return (a === b) + " " + (c === d) + " " + (d === e);
    }

    /** @returns {string} */
    export function constant() {
      const a = new Uint16Array(0);
      const b = new Uint16Array(0);
      const c = new Uint16Array([1, 2]);
      const d = new Uint16Array([1, 2]);
      const e = b;
      return (a === b) + " " + (b === e) + " " + (c === d);
    }

    /** @param {Uint8Array} a @param {number} n @returns {string} */
    export function given(a, n) {
      const b = new Uint8Array(n | 0);
      const c = b;
      return (a === b) + " " + (b === a) + " " + (b === c);
    }

    /** @param {Uint8Array} a @param {Uint8Array} b @returns {boolean} */
    export function both(a, b) { return a === b; }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("made", [0.0]), "false true true true"), (new("made", [1.0]), "false true true true"), (new("made", [2.0]), "false true true true"),
    (new("made", [5.0]), "false true true true"), (new("sorted", [0.0]), "1"), (new("sorted", [1.0]), "13"),
    (new("sorted", [2.0]), "203"), (new("sorted", [3.0]), "1037"), (new("sorted", [4.0]), "10347"),
    (new("sorted", [5.0]), "201347"), (new("sorted", [8.0]), "201234578"), (new("sorted", [9.0]), "1012345789"),
    (new("copied", [0.0]), "false false true"), (new("copied", [1.0]), "false false true"), (new("copied", [3.0]), "false false true"),
    (new("constant", []), "false true false"), (new("given", [new byte[0], 0.0]), "false false true"), (new("given", [new byte[0], 1.0]), "false false true"),
    (new("given", [new byte[] { 0 }, 1.0]), "false false true"), (new("given", [new byte[] { 0 }, 0.0]), "false false true"), (new("both", [new byte[] { 1 }, new byte[] { 1 }]), "false"),
    (new("both", [new byte[0], new byte[] { 1 }]), "false"), (new("both", [new byte[] { 1 }, new byte[0]]), "false")
  ];

  /// <summary>
  /// <c>absent(n, m)</c> of two arrays that are <c>null</c> for a negative length, which the frontends compare
  /// with no other array: bit 0 where they are one, bit 1 where the first is <c>null</c>.
  /// </summary>
  public static IrModule Absent {
    get {
      var type = IrType.Array(IrType.U32);
      var (n, m) = (new IrLocal("n", IrType.I32), new IrLocal("m", IrType.I32));
      var (a, b, bits) = (new IrLocal("a", type), new IrLocal("b", type), new IrLocal("bits", IrType.I32));
      static IrExpr Number(int value) => new IrConst(IrType.I32, value);
      var maybe = new IrFunction("maybe", false, type, [n], [], new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(n), Number(0)), new IrBlock([new IrReturn(new IrNull(type))]), null),
        new IrReturn(new IrNewArray(type, new IrLocalRef(n)))
      ]));
      IrStmt Set(IrExpr test, int bit) => new IrIf(test, new IrBlock([new IrAssign(bits, new IrBinary(IrBinaryOp.Or, new IrLocalRef(bits), Number(bit)))]), null);
      return new("Absent", [maybe, new IrFunction("absent", true, IrType.I32, [n, m], [a, b, bits], new IrBlock([
        new IrDeclare(a, new IrCall("maybe", type, [new IrLocalRef(n)])),
        new IrDeclare(b, new IrCall("maybe", type, [new IrLocalRef(m)])),
        new IrDeclare(bits, Number(0)),
        Set(new IrReferenceEquals(new IrLocalRef(a), new IrLocalRef(b)), 1),
        Set(new IrIsNull(new IrLocalRef(a)), 2),
        new IrReturn(new IrLocalRef(bits))
      ]))]);
    }
  }

  /// <summary>Every call of <see cref="Absent"/> with its value: <c>null</c> is one with <c>null</c> alone (ECMA-262 §7.2.15, ECMA-335 I.8.2.5.1).</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> AbsentCalls { get; } = [
    (new("absent", [-1, -1]), "3"), (new("absent", [-1, 0]), "2"), (new("absent", [0, -1]), "0"),
    (new("absent", [0, 0]), "0"), (new("absent", [-1, 2]), "2"), (new("absent", [2, -1]), "0"), (new("absent", [2, 2]), "0")
  ];

  /// <summary>Two arrays without elements that a caller gives: Go cannot tell whether they are one.</summary>
  public static PrototypeCall Undecided { get; } = new("both", [new byte[0], new byte[0]]);

}
