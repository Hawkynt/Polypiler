using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>Now</c>, <c>Date</c> and <c>Time</c> (#1936) on the host's clock (#2067): the wall clock read once
/// and moved by the zone's offset at that instant (<see cref="IrHostOp.WallClock"/>,
/// <see cref="IrHostOp.LocalOffset"/>), its whole seconds taken floored in <c>i64</c>, so that the large
/// count of nanoseconds is never rounded as a <c>Double</c>. The translation applies no
/// time zone of its own; the host's local time, with its zone and daylight saving, is the time the
/// functions give, as cscript gives the local time of the machine. A <c>Date</c> is the days since
/// 1899-12-30 with the time of day as their fraction, so 1970-01-01 is day 25569. <c>Now</c> keeps whole
/// seconds, as cscript's does; <c>Date</c> is the day without a time, <c>Time</c> the time without a
/// day. A clock before 1970 counts back from day 25569.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The day 1970-01-01 is as a <c>Date</c>.</summary>
  private const double Epoch = 25569;

  private const double SecondsPerDay = 86400;

  /// <summary>The nanoseconds of a second.</summary>
  private const long Second = 1_000_000_000;

  /// <summary>The whole seconds of the local time since 1970-01-01 00:00 local time, floored, in a temporary.</summary>
  private IrExpr ClockSeconds() {
    var wall = this.Temporary(IrType.I64, IrHost.Of(IrHostOp.WallClock));
    var local = this.Temporary(IrType.I64, new IrBinary(IrBinaryOp.Add, new IrLocalRef(wall),
      new IrBinary(IrBinaryOp.Multiply, IrHost.Of(IrHostOp.LocalOffset, new IrLocalRef(wall)), I64(Second))));
    // Floored, before 1970 too: the nanoseconds past the whole second are taken off first, so the division is exact.
    var past = new IrBinary(IrBinaryOp.Remainder, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Remainder, new IrLocalRef(local), I64(Second)), I64(Second)), I64(Second));
    var seconds = new IrBinary(IrBinaryOp.Divide, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(local), past), I64(Second));
    return new IrLocalRef(this.Temporary(IrType.F64, new IrConvert(IrType.F64, seconds)));
  }

  private static IrExpr Floor(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [value]);

  private static IrExpr Days(IrExpr seconds) => new IrBinary(IrBinaryOp.Divide, seconds, Float(IrType.F64, SecondsPerDay));

  /// <summary><c>Now</c>: the day and the time of the clock, to the second.</summary>
  private VbaValue Now()
    => new(new IrBinary(IrBinaryOp.Add, Float(IrType.F64, Epoch), Days(this.ClockSeconds())), VbaType.Date);

  /// <summary><c>Date</c>: the day of the clock, without a time.</summary>
  private VbaValue Today()
    => new(new IrBinary(IrBinaryOp.Add, Float(IrType.F64, Epoch), Floor(Days(this.ClockSeconds()))), VbaType.Date);

  /// <summary><c>Time</c>: the time of day of the clock, to the second, without a day.</summary>
  private VbaValue TimeOfDay() {
    var seconds = this.ClockSeconds();
    var midnight = new IrBinary(IrBinaryOp.Multiply, Floor(Days(seconds)), Float(IrType.F64, SecondsPerDay));
    return new(Days(new IrBinary(IrBinaryOp.Subtract, seconds, midnight)), VbaType.Date);
  }

}
