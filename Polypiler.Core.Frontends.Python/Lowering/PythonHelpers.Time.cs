using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>time.sleep</c> on the clock of the IR (#2068), as CPython 3.14's <c>pytime.c</c> converts the
/// seconds with <c>_PyTime_ROUND_TIMEOUT</c>, away from zero: a NaN is a <c>ValueError</c>, nanoseconds
/// beyond the 64 bits of <c>PyTime_t</c> an <c>OverflowError</c>, and a negative count a
/// <c>ValueError</c>, in that order.
/// </summary>
internal sealed partial class PythonHelpers {

  private const string SleepNegative = "sleep length must be non-negative";
  private const string SleepOverflow = "timestamp out of range for C PyTime_t";

  /// <summary>The largest count of whole seconds whose nanoseconds a <c>PyTime_t</c> holds.</summary>
  private const long SleepSeconds = long.MaxValue / 1_000_000_000;

  /// <summary>
  /// The sleep of a checked count of nanoseconds, as CPython 3.14's <c>pysleep</c> does it on Linux: the
  /// deadline is the monotonic clock plus the count, saturated at <c>PyTime_t</c>'s maximum, and
  /// <c>clock_nanosleep</c> rejects a deadline at that maximum, which CPython raises as
  /// <c>OSError(22, 'Invalid argument')</c>.
  /// </summary>
  private IrCall SleepFor(IrExpr nanoseconds)
    => this.Call("PyTimeSleepFor", IrType.Void, [nanoseconds], made => {
      var (ns, now) = (Local("ns", IrType.I64), Local("now", IrType.I64));
      return Function(made, IrType.Void, [ns], [now],
        new IrDeclare(now, IrHost.Of(IrHostOp.MonotonicClock)),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(ns), Binary(IrBinaryOp.Subtract, Int(long.MaxValue), Ref(now))),
          new IrThrow(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [new IrStrConst("Invalid argument"), Int32((int)IrIoErrorKind.InvalidArgument)]))),
        new IrExprStmt(IrHost.Of(IrHostOp.Sleep, Ref(ns))),
        new IrReturn(null));
    });

  /// <summary><c>time.sleep(x)</c> of a <c>float</c>.</summary>
  public IrCall SleepFloat(IrExpr x)
    => this.Call("PyTimeSleepFloat", IrType.Void, [x], made => {
      var (seconds, d) = (Local("x", IrType.F64), Local("d", IrType.F64));
      var ns = Local("ns", IrType.I64);
      return Function(made, IrType.Void, [seconds], [d, ns],
        If(Intrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, Ref(seconds)), Raise(IrExceptionClass.ArgumentException, "Invalid value NaN (not a number)")),
        new IrDeclare(d, Binary(IrBinaryOp.Multiply, Ref(seconds), Float(1e9))),
        If(Binary(IrBinaryOp.GreaterOrEqual, Ref(d), Float(0)), Assign(d, Intrinsic(IrIntrinsicOp.Ceiling, IrType.F64, Ref(d)))),
        If(Binary(IrBinaryOp.Less, Ref(d), Float(0)), Assign(d, Intrinsic(IrIntrinsicOp.Floor, IrType.F64, Ref(d)))),
        If(Not(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, Ref(d), Float(-9.223372036854775808e18)), Binary(IrBinaryOp.Less, Ref(d), Float(9.223372036854775808e18)))),
          Raise(IrExceptionClass.OverflowException, SleepOverflow)),
        new IrDeclare(ns, new IrConvert(IrType.I64, Ref(d), IrConversion.Saturate)),
        If(Binary(IrBinaryOp.Less, Ref(ns), Int(0)), Raise(IrExceptionClass.ArgumentException, SleepNegative)),
        new IrExprStmt(this.SleepFor(Ref(ns))),
        new IrReturn(null));
    });

  /// <summary><c>time.sleep(n)</c> of an <c>int</c>: whole seconds, which must fit <c>PyTime_t</c> as nanoseconds.</summary>
  public IrCall SleepInt(IrExpr n)
    => this.Call("PyTimeSleepInt", IrType.Void, [n], made => {
      var seconds = Local("n", IrType.BigInt);
      return Function(made, IrType.Void, [seconds], [],
        If(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, Ref(seconds), Big(-SleepSeconds)), Binary(IrBinaryOp.Greater, Ref(seconds), Big(SleepSeconds))),
          Raise(IrExceptionClass.OverflowException, SleepOverflow)),
        If(Binary(IrBinaryOp.Less, Ref(seconds), Big(0)), Raise(IrExceptionClass.ArgumentException, SleepNegative)),
        new IrExprStmt(this.SleepFor(Binary(IrBinaryOp.Multiply, new IrConvert(IrType.I64, Ref(seconds), IrConversion.Trap), Int(1_000_000_000)))),
        new IrReturn(null));
    });

}
