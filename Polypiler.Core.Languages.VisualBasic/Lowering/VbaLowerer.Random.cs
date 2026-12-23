using System.Collections.Generic;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Timer</c>, <c>Rnd</c> and <c>Randomize</c> (#1885). <c>Timer</c> is the seconds since local
/// midnight of the host's clock (<see cref="IrHostOp.WallClock"/> moved by <see cref="IrHostOp.LocalOffset"/>), a <c>Single</c>. <c>Rnd</c> is Visual
/// Basic's own generator, converted from Wine's <c>dlls/vbscript/global.c</c> (LGPL-2.1-or-later), whose
/// constants are Microsoft's: a state of 24 bits, <c>&amp;H50000</c> at the start, stepped by
/// <c>state * &amp;H43FD43FD + &amp;HC39EC3</c>, the value <c>state / 2^24</c>. A negative argument
/// seeds the state from its bits as a <c>Single</c>, 0 repeats the last value. <c>Randomize n</c> mixes the
/// high word of <c>n</c> as a <c>Double</c> into the state and keeps its low byte; without an argument
/// it takes <c>Timer</c>.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The state of <c>Rnd</c>, made when the module first uses it.</summary>
  private IrGlobal? _rnd;

  private IrGlobal Rnd => this._rnd ??= new IrGlobal("RndState", IrType.I32, I32(0x50000));

  /// <summary>The global of <c>Rnd</c> the module uses.</summary>
  private IEnumerable<IrGlobal> RndGlobals() => this._rnd is { } state ? [state] : [];

  private static IrExpr I64(long value) => new IrConst(IrType.I64, value);

  private static IrExpr Float(IrType type, double value) => new IrConst(type, IrOperators.Bits(type, value));

  /// <summary>The nanoseconds of a day.</summary>
  private const long Day = 86_400_000_000_000;

  /// <summary>
  /// <c>Timer</c>: the seconds since local midnight, with their fraction, as a <c>Single</c>. The wall
  /// clock is read once; local time is <c>w + LocalOffset(w) * 10^9</c>, and its nanoseconds of the day,
  /// taken in <c>i64</c> before any rounding, are divided into seconds.
  /// </summary>
  private VbaValue Timer() {
    var wall = this.Temporary(IrType.I64, IrHost.Of(IrHostOp.WallClock));
    var local = new IrBinary(IrBinaryOp.Add, new IrLocalRef(wall),
      new IrBinary(IrBinaryOp.Multiply, IrHost.Of(IrHostOp.LocalOffset, new IrLocalRef(wall)), I64(1_000_000_000)));
    // Floored: an instant before 1970 is still a time of its day.
    var day = new IrBinary(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Remainder, local, I64(Day)), I64(Day)), I64(Day));
    var seconds = new IrBinary(IrBinaryOp.Divide, new IrConvert(IrType.F64, day), Float(IrType.F64, 1e9));
    return new(new IrConvert(IrType.F32, seconds), VbaType.Single);
  }

  /// <summary><c>PlyRndNext(v)</c>: the state after <paramref name="v"/>, <c>(v * &amp;H43FD43FD + &amp;HC39EC3) And &amp;HFFFFFF</c> in 32 bits.</summary>
  private IrExpr RndNext(IrExpr state) {
    this._objectHelpers.TryAdd("PlyRndNext", () => {
      var v = new IrLocal("v", IrType.I64);
      var next = new IrBinary(IrBinaryOp.And, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(v), I64(0x43FD43FD)), I64(0xC39EC3)), I64(0xFFFFFF));
      return new IrFunction("PlyRndNext", false, IrType.I32, [v], [], new IrBlock([new IrReturn(new IrConvert(IrType.I32, next))]));
    });
    return new IrCall("PlyRndNext", IrType.I32, [state]);
  }

  /// <summary>
  /// <c>Rnd</c> or <c>Rnd(x)</c>: a step of the state for no argument or a positive one, the state seeded
  /// from the bits of a negative one first, the state as it is for 0; the value is the state over 2^24.
  /// </summary>
  private VbaValue RandomNumber(IReadOnlyList<VbaExpr> arguments, int line) {
    var state = this.Rnd;
    if (arguments.Count == 0) {
      this._pending.Add(new IrGlobalAssign(state, this.RndNext(new IrConvert(IrType.I64, new IrGlobalRef(state)))));
    } else {
      var x = this.Temporary(IrType.F32, this.Coerce(this.LetValue(this.Expression(arguments[0])), VbaType.Single, line));
      // The bits of the Single as an unsigned number, and its top byte added.
      var bits = new IrBinary(IrBinaryOp.And, new IrConvert(IrType.I64, new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I32, [new IrLocalRef(x)])), I64(0xFFFFFFFF));
      var held = this.Temporary(IrType.I64, bits);
      var seeded = this.RndNext(new IrBinary(IrBinaryOp.Add, new IrLocalRef(held), new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(held), I32(24))));
      var stepped = this.RndNext(new IrConvert(IrType.I64, new IrGlobalRef(state)));
      this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(x), Float(IrType.F32, 0)),
        new IrBlock([new IrGlobalAssign(state, seeded)]),
        new IrBlock([new IrIf(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(x), Float(IrType.F32, 0)), new IrBlock([new IrGlobalAssign(state, stepped)]), null)])));
    }

    // Read now: a later Rnd of the same statement steps the state again.
    var value = this.Temporary(IrType.F32, new IrBinary(IrBinaryOp.Divide, new IrConvert(IrType.F32, new IrGlobalRef(state)), Float(IrType.F32, 16777216)));
    return new(new IrLocalRef(value), VbaType.Single);
  }

  /// <summary>
  /// <c>Randomize [n]</c>: the high word of <c>n</c> as a <c>Double</c>, folded to 16 bits, as the bits 8
  /// to 23 of the state, whose low byte stays; <c>Timer</c> for no argument.
  /// </summary>
  private IEnumerable<IrStmt> Randomize(IReadOnlyList<VbaExpr> arguments, int line) {
    if (arguments.Count > 1)
      throw this.Unresolved(line, $"Randomize takes 0 or 1 arguments, not {arguments.Count}");
    var number = arguments.Count == 0
      ? new IrConvert(IrType.F64, Timer().Expr)
      : this.Coerce(this.LetValue(this.Expression(arguments[0] is VbaParenthesized parenthesized ? parenthesized.Inner : arguments[0])), VbaType.Double, line);
    var high = this.Temporary(IrType.I64, new IrBinary(IrBinaryOp.ShiftRightLogical, new IrIntrinsic(IrIntrinsicOp.FloatBits, IrType.I64, [number]), I32(32)));
    var folded = new IrBinary(IrBinaryOp.Xor, new IrLocalRef(high), new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(high), I32(16)));
    var state = this.Rnd;
    var seed = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.ShiftLeft, new IrBinary(IrBinaryOp.And, folded, I64(0xFFFF)), I32(8)),
      new IrBinary(IrBinaryOp.And, new IrConvert(IrType.I64, new IrGlobalRef(state)), I64(0xFF)));
    return [new IrGlobalAssign(state, new IrConvert(IrType.I32, seed))];
  }

}
