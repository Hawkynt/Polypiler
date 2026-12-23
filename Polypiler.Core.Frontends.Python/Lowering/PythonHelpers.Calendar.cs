using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The calendar of <c>time</c> (#2069) on the clock of the IR, as CPython 3.14 computes it on glibc:
/// <c>gmtime</c> and <c>localtime</c> break an instant down by the proleptic Gregorian calendar (Howard
/// Hinnant's <c>civil_from_days</c> and <c>days_from_civil</c>, public domain), <c>localtime</c> at the
/// offset <c>LocalOffset</c> gives; <c>mktime</c> is glibc's search for <c>tm_isdst == -1</c> (gnulib
/// <c>lib/mktime.c</c>, LGPL-2.1-or-later, converted), with its offset cache; <c>asctime</c>,
/// <c>strftime</c>'s checks and the checks of a time tuple are those of CPython's
/// <c>Modules/timemodule.c</c>.
/// </summary>
/// <remarks>
/// A <c>struct_time</c> is held as ten <c>i64</c>s: its nine fields, then <c>tm_gmtoff</c>. The same
/// struct also carries C's <c>struct tm</c> once a time tuple is checked: <c>tm_year</c> counts from
/// 1900, <c>tm_mon</c> and <c>tm_yday</c> from 0, and <c>tm_wday</c> from Sunday.
/// </remarks>
internal sealed partial class PythonHelpers {

  private const string TimeOverflow = "timestamp out of range for platform time_t";
  private const string MktimeOverflow = "mktime argument out of range";
  private const string ValueTooLarge = "Value too large for defined data type";
  private const long Day = 86400;

  /// <summary>The seconds of the instants whose nanoseconds an <c>i64</c> holds: from 1677 to 2262.</summary>
  private const long InstantSeconds = long.MaxValue / 1_000_000_000;

  /// <summary>The instants whose year C's <c>int</c> <c>tm_year</c> holds, at the offset 0: years -2147481748 to 2147485547.</summary>
  private const long FirstSecond = -67768040609740800, LastSecond = 67768036191676799;

  private static readonly string[] _dayAbbreviations = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
  private static readonly string[] _dayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
  private static readonly string[] _monthAbbreviations = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  private static readonly string[] _monthNames = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

  /// <summary>The days before each month of a common year and of a leap year (gnulib's <c>__mon_yday</c>).</summary>
  private static readonly long[] _monthDays = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334], _leapMonthDays = [0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335];

  /// <summary>The IR type of a <c>struct_time</c>.</summary>
  public static IrType StructTime => PyTypes.Ir(PyType.StructTime(TimeOrigin.Utc));

  private static IrExpr Field(IrExpr time, int index) => new IrFieldLoad(time, StructTime.StructType!.Fields[index]);

  private static IrExpr Times(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Multiply, left, right);

  private static IrExpr Over(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Divide, left, right);

  private static IrExpr FloorOver(IrExpr left, long right) => Intrinsic(IrIntrinsicOp.DivFloor, IrType.I64, left, Int(right));

  private static IrExpr FloorModulo(IrExpr left, long right) => Intrinsic(IrIntrinsicOp.ModFloor, IrType.I64, left, Int(right));

  private static IrExpr Greater(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Greater, left, right);

  private static IrExpr One(IrExpr condition) => Choose(condition, Int(1), Int(0));

  /// <summary>The value at an index of a table of constants.</summary>
  private static IrExpr Lookup<T>(IrExpr index, IReadOnlyList<T> table, System.Func<T, IrExpr> constant) {
    var chosen = constant(table[^1]);
    for (var at = table.Count - 2; at >= 0; at--)
      chosen = Choose(Equal(index, Int(at)), constant(table[at]), chosen);

    return chosen;
  }

  /// <summary>Whether a year of the proleptic Gregorian calendar is a leap year.</summary>
  private static IrExpr Leap(IrExpr year)
    => And(Equal(FloorModulo(year, 4), Int(0)), Or(Binary(IrBinaryOp.NotEqual, FloorModulo(year, 100), Int(0)), Equal(FloorModulo(year, 400), Int(0))));

  /// <summary>The seconds of a <c>float</c> as CPython's <c>_PyTime_ObjectToTime_t</c> floors them: a NaN is a <c>ValueError</c>, beyond <c>time_t</c> an <c>OverflowError</c>.</summary>
  public IrCall TimeOfFloat(IrExpr x)
    => this.Call("PyTimeOfFloat", IrType.I64, [x], made => {
      var (seconds, d) = (Local("x", IrType.F64), Local("d", IrType.F64));
      return Function(made, IrType.I64, [seconds], [d],
        If(Intrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, Ref(seconds)), Raise(IrExceptionClass.ArgumentException, "Invalid value NaN (not a number)")),
        new IrDeclare(d, Intrinsic(IrIntrinsicOp.Floor, IrType.F64, Ref(seconds))),
        If(Not(And(Binary(IrBinaryOp.GreaterOrEqual, Ref(d), Float(-9.223372036854775808e18)), Less(Ref(d), Float(9.223372036854775808e18)))),
          Raise(IrExceptionClass.OverflowException, TimeOverflow)),
        Return(new IrConvert(IrType.I64, Ref(d), IrConversion.Saturate)));
    });

  /// <summary>The seconds of an <c>int</c>, which must fit <c>time_t</c>.</summary>
  public IrCall TimeOfInt(IrExpr n)
    => this.Call("PyTimeOfInt", IrType.I64, [n], made => {
      var seconds = Local("n", IrType.BigInt);
      return Function(made, IrType.I64, [seconds], [],
        If(Or(Less(Ref(seconds), Big(long.MinValue)), Greater(Ref(seconds), Big(long.MaxValue))), Raise(IrExceptionClass.OverflowException, TimeOverflow)),
        Return(new IrConvert(IrType.I64, Ref(seconds), IrConversion.Trap)));
    });

  /// <summary>The days from 1970-01-01 to a date of the proleptic Gregorian calendar (Hinnant's <c>days_from_civil</c>).</summary>
  public IrCall DaysFromCivil(IrExpr year, IrExpr month, IrExpr day)
    => this.Call("PyDaysFromCivil", IrType.I64, [year, month, day], made => {
      var (y, m, d) = (Local("y", IrType.I64), Local("m", IrType.I64), Local("d", IrType.I64));
      var (era, yoe, doy) = (Local("era", IrType.I64), Local("yoe", IrType.I64), Local("doy", IrType.I64));
      return Function(made, IrType.I64, [y, m, d], [era, yoe, doy],
        If(Binary(IrBinaryOp.LessOrEqual, Ref(m), Int(2)), Assign(y, Minus(Ref(y), Int(1)))),
        new IrDeclare(era, FloorOver(Ref(y), 400)),
        new IrDeclare(yoe, Minus(Ref(y), Times(Ref(era), Int(400)))),
        new IrDeclare(doy, Plus(Over(Plus(Times(Int(153), Choose(Greater(Ref(m), Int(2)), Minus(Ref(m), Int(3)), Plus(Ref(m), Int(9)))), Int(2)), Int(5)), Minus(Ref(d), Int(1)))),
        Return(Minus(Plus(Times(Ref(era), Int(146097)), Plus(Minus(Plus(Times(Ref(yoe), Int(365)), Over(Ref(yoe), Int(4))), Over(Ref(yoe), Int(100))), Ref(doy))), Int(719468))));
    });

  /// <summary>
  /// An instant broken down at an offset, as <c>gmtime</c> (offset 0) and <c>localtime</c> give it: the
  /// fields of a <c>struct_time</c>, the DST flag given, and the offset as <c>tm_gmtoff</c>. A year beyond
  /// C's <c>int</c> is the <c>OSError</c> of glibc's <c>EOVERFLOW</c>, with its text.
  /// </summary>
  public IrCall TimeBroken(IrExpr seconds, IrExpr offset, IrExpr isDst)
    => this.Call("PyTimeBroken", StructTime, [seconds, offset, isDst], made => {
      var (t, off, dst) = (Local("t", IrType.I64), Local("offset", IrType.I64), Local("isdst", IrType.I64));
      var (local, fields) = (Local("local", IrType.I64), Local("fields", StructTime));
      return Function(made, StructTime, [t, off, dst], [local, fields],
        If(Or(Less(Ref(t), Int(FirstSecond - Day)), Greater(Ref(t), Int(LastSecond + Day))), RaiseValueTooLarge()),
        new IrDeclare(local, Plus(Ref(t), Ref(off))),
        If(Or(Less(Ref(local), Int(FirstSecond)), Greater(Ref(local), Int(LastSecond))), RaiseValueTooLarge()),
        new IrDeclare(fields, this.TimeFields(Ref(local), Ref(dst), Ref(off))),
        // CPython adds 1900 to tm_year in C's int, so the years past INT_MAX wrap around.
        If(Greater(Field(Ref(fields), 0), Int(int.MaxValue)), Assign(fields, MakeStruct(StructTime, Enumerable.Range(0, 10)
          .Select(index => index == 0 ? Minus(Field(Ref(fields), 0), Int(1L << 32)) : Field(Ref(fields), index))))),
        Return(Ref(fields)));
    });

  /// <summary>The fields of a local time in seconds, as <see cref="TimeBroken"/> gives them, without its checks: any instant of an <c>i64</c> a calendar can hold.</summary>
  private IrCall TimeFields(IrExpr seconds, IrExpr isDst, IrExpr offset)
    => this.Call("PyTimeFields", StructTime, [seconds, isDst, offset], made => {
      var (local, off, dst) = (Local("local", IrType.I64), Local("offset", IrType.I64), Local("isdst", IrType.I64));
      var (days, second, z, era, doe, yoe, doy, mp, y, m, d) = (Local("days", IrType.I64), Local("second", IrType.I64),
        Local("z", IrType.I64), Local("era", IrType.I64), Local("doe", IrType.I64), Local("yoe", IrType.I64), Local("doy", IrType.I64),
        Local("mp", IrType.I64), Local("y", IrType.I64), Local("m", IrType.I64), Local("d", IrType.I64));
      return Function(made, StructTime, [local, dst, off], [days, second, z, era, doe, yoe, doy, mp, y, m, d],
        new IrDeclare(days, FloorOver(Ref(local), Day)),
        new IrDeclare(second, FloorModulo(Ref(local), Day)),
        new IrDeclare(z, Plus(Ref(days), Int(719468))),
        new IrDeclare(era, FloorOver(Ref(z), 146097)),
        new IrDeclare(doe, Minus(Ref(z), Times(Ref(era), Int(146097)))),
        new IrDeclare(yoe, Over(Minus(Plus(Minus(Ref(doe), Over(Ref(doe), Int(1460))), Over(Ref(doe), Int(36524))), Over(Ref(doe), Int(146096))), Int(365))),
        new IrDeclare(y, Plus(Ref(yoe), Times(Ref(era), Int(400)))),
        new IrDeclare(doy, Minus(Ref(doe), Minus(Plus(Times(Int(365), Ref(yoe)), Over(Ref(yoe), Int(4))), Over(Ref(yoe), Int(100))))),
        new IrDeclare(mp, Over(Plus(Times(Int(5), Ref(doy)), Int(2)), Int(153))),
        new IrDeclare(d, Plus(Minus(Ref(doy), Over(Plus(Times(Int(153), Ref(mp)), Int(2)), Int(5))), Int(1))),
        new IrDeclare(m, Choose(Less(Ref(mp), Int(10)), Plus(Ref(mp), Int(3)), Minus(Ref(mp), Int(9)))),
        If(Binary(IrBinaryOp.LessOrEqual, Ref(m), Int(2)), Assign(y, Plus(Ref(y), Int(1)))),
        Return(MakeStruct(StructTime, [
          Ref(y), Ref(m), Ref(d), Over(Ref(second), Int(3600)), Over(Remainder(Ref(second), 3600), Int(60)), Remainder(Ref(second), 60),
          FloorModulo(Plus(Ref(days), Int(3)), 7), Plus(Minus(Ref(days), this.DaysFromCivil(Ref(y), Int(1), Int(1))), Int(1)), Ref(dst), Ref(off)])));
    });

  /// <summary>glibc's <c>EOVERFLOW</c> as CPython raises it: an <c>OSError</c> of errno 75 and its text.</summary>
  private static IrThrow RaiseValueTooLarge()
    => new(new IrNew(IrType.Object(IrExceptionClass.IoError), IrExceptionClass.IoErrorOfKind, [new IrStrConst(ValueTooLarge), Int32((int)IrIoErrorKind.ValueTooLarge)]));

  private static IrExpr Remainder(IrExpr left, long right) => Binary(IrBinaryOp.Remainder, left, Int(right));

  /// <summary>
  /// The instant in nanoseconds whose zone type stands for an instant in seconds, as the operations of the
  /// zone take it: an instant before 1677 takes that of 1677, which is the zone's first (its local mean
  /// time); one after 2262 that of the same day of the first year from 2040 that has its calendar - leap
  /// or not, and the weekday of 1 January - as a zone's rules beyond its table repeat by the calendar.
  /// </summary>
  private IrCall TimeZoneInstant(IrExpr seconds)
    => this.Call("PyTimeZoneInstant", IrType.I64, [seconds], made => {
      var t = Local("t", IrType.I64);
      var (year, first, other) = (Local("year", IrType.I64), Local("first", IrType.I64), Local("other", IrType.I64));
      IrExpr Nanoseconds(IrExpr instant) => Times(instant, Int(1_000_000_000));
      IrExpr Weekday(IrExpr days) => FloorModulo(Plus(days, Int(3)), 7);
      return Function(made, IrType.I64, [t], [year, first, other],
        If(Less(Ref(t), Int(-InstantSeconds)), Return(Nanoseconds(Int(-InstantSeconds)))),
        If(Binary(IrBinaryOp.LessOrEqual, Ref(t), Int(InstantSeconds)), Return(Nanoseconds(Ref(t)))),
        new IrDeclare(year, Field(this.TimeFields(Ref(t), Int(0), Int(0)), 0)),
        new IrDeclare(first, this.DaysFromCivil(Ref(year), Int(1), Int(1))),
        new IrDeclare(other, Int(2040)),
        new IrWhile(Not(And(Equal(Leap(Ref(other)), Leap(Ref(year))), Equal(Weekday(this.DaysFromCivil(Ref(other), Int(1), Int(1))), Weekday(Ref(first))))),
          Block(Assign(other, Plus(Ref(other), Int(1))))),
        Return(Nanoseconds(Minus(Ref(t), Times(Minus(Ref(first), this.DaysFromCivil(Ref(other), Int(1), Int(1))), Int(Day))))));
    });

  /// <summary>The offset of the zone at an instant in seconds, by <c>LocalOffset</c> of the instant that stands for it.</summary>
  public IrCall TimeLocalOffset(IrExpr seconds)
    => this.Call("PyTimeLocalOffset", IrType.I64, [seconds], made => {
      var t = Local("t", IrType.I64);
      return Function(made, IrType.I64, [t], [], Return(IrHost.Of(IrHostOp.LocalOffset, this.TimeZoneInstant(Ref(t)))));
    });

  /// <summary>The DST flag of the zone type at an instant in seconds, by <c>LocalIsDst</c> (#2077).</summary>
  public IrCall TimeLocalIsDst(IrExpr seconds)
    => this.Call("PyTimeLocalIsDst", IrType.Bool, [seconds], made => {
      var t = Local("t", IrType.I64);
      return Function(made, IrType.Bool, [t], [], Return(IrHost.Of(IrHostOp.LocalIsDst, this.TimeZoneInstant(Ref(t)))));
    });

  /// <summary>The abbreviation of the zone type at an instant in seconds, by <c>LocalAbbreviation</c> (#2077).</summary>
  public IrCall TimeLocalAbbreviation(IrExpr seconds)
    => this.Call("PyTimeLocalAbbreviation", IrType.String, [seconds], made => {
      var t = Local("t", IrType.I64);
      return Function(made, IrType.String, [t], [], Return(IrHost.Of(IrHostOp.LocalAbbreviation, this.TimeZoneInstant(Ref(t)))));
    });

  /// <summary>
  /// <c>tm_zone</c> of a <c>struct_time</c> <c>localtime</c> gave (#2077): the abbreviation of the zone type
  /// at the instant its fields and <c>tm_gmtoff</c> name, which is the instant it was broken down from.
  /// </summary>
  public IrCall TimeZoneOf(IrExpr time)
    => this.Call("PyTimeZoneOf", IrType.String, [time], made => {
      var given = Local("t", StructTime);
      return Function(made, IrType.String, [given], [], Return(this.TimeLocalAbbreviation(this.TimeInstant(Ref(given)))));
    });

  /// <summary>
  /// <c>time.timezone</c>, <c>time.altzone</c> and <c>time.daylight</c> (#2077), as CPython 3.14's
  /// <c>init_timezone</c> computes them on glibc: from the offsets of the local times at the start of the
  /// current year in its average length, <c>(365 * 24 + 6) * 3600</c> seconds, and half a year later; the
  /// higher offset is daylight time, so the southern hemisphere swaps the two.
  /// </summary>
  public IrCall TimeZoneValue(string name)
    => this.Call($"PyTime{char.ToUpperInvariant(name[0])}{name[1..]}", IrType.I64, [], made => {
      var (start, jan, jul) = (Local("start", IrType.I64), Local("janzone", IrType.I64), Local("julzone", IrType.I64));
      return Function(made, IrType.I64, [], [start, jan, jul],
        new IrDeclare(start, TimeStart()),
        new IrDeclare(jan, Minus(Int(0), this.TimeLocalOffset(Ref(start)))),
        new IrDeclare(jul, Minus(Int(0), this.TimeLocalOffset(Plus(Ref(start), Int(HalfYear))))),
        Return(name switch {
          "daylight" => One(Binary(IrBinaryOp.NotEqual, Ref(jan), Ref(jul))),
          "timezone" => Choose(Less(Ref(jan), Ref(jul)), Ref(jul), Ref(jan)),
          _ => Choose(Less(Ref(jan), Ref(jul)), Ref(jan), Ref(jul))
        }));
    });

  /// <summary><c>time.tzname[i]</c> (#2077): the abbreviations of the two local times of <see cref="TimeZoneValue"/>, standard time first.</summary>
  public IrCall TimeZoneName(bool daylight)
    => this.Call($"PyTimeZoneName{(daylight ? 1 : 0)}", IrType.String, [], made => {
      var start = Local("start", IrType.I64);
      (IrExpr january, IrExpr july) = (Ref(start), Plus(Ref(start), Int(HalfYear)));
      var swapped = Less(Minus(Int(0), this.TimeLocalOffset(january)), Minus(Int(0), this.TimeLocalOffset(july)));
      var (first, second) = daylight ? (july, january) : (january, july);
      return Function(made, IrType.String, [], [start],
        new IrDeclare(start, TimeStart()),
        Return(Choose(swapped, this.TimeLocalAbbreviation(second), this.TimeLocalAbbreviation(first))));
    });

  /// <summary>The average year of <c>init_timezone</c>, <c>(365 * 24 + 6) * 3600</c> seconds.</summary>
  private const long AverageYear = (365 * 24 + 6) * 3600, HalfYear = AverageYear / 2;

  /// <summary>The first instant of <c>init_timezone</c>: the clock's seconds rounded down to a multiple of the average year.</summary>
  private static IrExpr TimeStart()
    => Times(Over(Intrinsic(IrIntrinsicOp.DivFloor, IrType.I64, IrHost.Of(IrHostOp.WallClock), Int(1_000_000_000)), Int(AverageYear)), Int(AverageYear));

  /// <summary>
  /// <c>localtime</c>: the instant broken down at the zone's offset at it. Its DST flag is -1 here, and
  /// read of the zone's type record where it is used (<see cref="TimeWithDst"/>, #2077), so that a host
  /// without the record breaks local time down still.
  /// </summary>
  public IrCall Localtime(IrExpr seconds)
    => this.Call("PyLocaltime", StructTime, [seconds], made => {
      var t = Local("t", IrType.I64);
      return Function(made, StructTime, [t], [], Return(this.TimeBroken(Ref(t), this.TimeLocalOffset(Ref(t)), Int(-1))));
    });

  /// <summary>A <c>struct_time</c> of <c>localtime</c> with the DST flag of the zone type at its instant (#2077).</summary>
  public IrCall TimeWithDst(IrExpr time)
    => this.Call("PyTimeWithDst", StructTime, [time], made => {
      var given = Local("t", StructTime);
      return Function(made, StructTime, [given], [], Return(MakeStruct(StructTime, Enumerable.Range(0, 10)
        .Select(index => index == PyStructTime.IsDst ? One(this.TimeLocalIsDst(this.TimeInstant(Ref(given)))) : Field(Ref(given), index)))));
    });

  /// <summary>The instant a <c>struct_time</c> of <c>localtime</c> was broken down from: its fields as UTC, less <c>tm_gmtoff</c>.</summary>
  private IrExpr TimeInstant(IrExpr time)
    => Minus(Plus(Times(this.DaysFromCivil(Field(time, 0), Field(time, 1), Field(time, 2)), Int(Day)),
      Plus(Plus(Times(Field(time, 3), Int(3600)), Times(Field(time, 4), Int(60))), Field(time, 5))), Field(time, PyStructTime.GmtOff));

  /// <summary>A tuple of nine <c>int</c>s or <c>bool</c>s as a <c>struct_time</c> whose <c>tm_gmtoff</c> is 0, as C's <c>struct tm</c> starts zeroed.</summary>
  public IrCall TimeOfTuple(IrExpr tuple, IReadOnlyList<bool> bools)
    => this.Call($"PyTimeOfTuple_{string.Concat(bools.Select(isBool => isBool ? 'b' : 'i'))}", StructTime, [tuple], made => {
      var given = Local("tuple", tuple.Type);
      var fields = tuple.Type.StructType!.Fields;
      return Function(made, StructTime, [given], [], Return(MakeStruct(StructTime, Enumerable.Range(0, bools.Count)
        .Select(index => bools[index] ? Choose(new IrFieldLoad(Ref(given), fields[index]), Int(1), Int(0)) : (IrExpr)new IrFieldLoad(Ref(given), fields[index]))
        .Append(Int(0)))));
    });

  /// <summary>
  /// A time tuple as CPython's <c>gettmarg</c> takes it into C's <c>struct tm</c>: each field a C
  /// <c>int</c>, else an <c>OverflowError</c>; a year below <c>INT_MIN + 1900</c> one too; then the
  /// year from 1900, the month and the day of the year from 0, and the weekday from Sunday.
  /// </summary>
  public IrCall TimeTuple(IrExpr time)
    => this.Call("PyTimeTuple", StructTime, [time], made => {
      var given = Local("t", StructTime);
      var checks = Enumerable.Range(0, PyStructTime.Fields.Count).Select(index => (IrStmt)Block(
        If(Greater(Field(Ref(given), index), Int(int.MaxValue)), Raise(IrExceptionClass.OverflowException, "signed integer is greater than maximum")),
        If(Less(Field(Ref(given), index), Int(int.MinValue)), Raise(IrExceptionClass.OverflowException, "signed integer is less than minimum"))));
      return Function(made, StructTime, [given], [], [
        .. checks,
        If(Less(Field(Ref(given), 0), Int(int.MinValue + 1900L)), Raise(IrExceptionClass.OverflowException, "year out of range")),
        Return(MakeStruct(StructTime, [
          Minus(Field(Ref(given), 0), Int(1900)), Minus(Field(Ref(given), 1), Int(1)), Field(Ref(given), 2), Field(Ref(given), 3), Field(Ref(given), 4),
          Field(Ref(given), 5), Remainder(Plus(Field(Ref(given), 6), Int(1)), 7), Minus(Field(Ref(given), 7), Int(1)), Field(Ref(given), 8), Field(Ref(given), 9)]))]);
    });

  /// <summary>CPython's <c>checktm</c> of a <c>struct tm</c> before <c>asctime</c> and <c>strftime</c>: a month or a day of the year of -1 and a day of 0 become the lowest, any other value out of its range is a <c>ValueError</c>.</summary>
  public IrCall TimeChecked(IrExpr tm)
    => this.Call("PyTimeChecked", StructTime, [tm], made => {
      var (given, month, day, yday) = (Local("tm", StructTime), Local("month", IrType.I64), Local("day", IrType.I64), Local("yday", IrType.I64));
      IrStmt Range(IrExpr value, long low, long high, string message)
        => If(Or(Less(value, Int(low)), Greater(value, Int(high))), Raise(IrExceptionClass.ArgumentException, message));
      return Function(made, StructTime, [given], [month, day, yday],
        new IrDeclare(month, Field(Ref(given), 1)),
        If(Equal(Ref(month), Int(-1)), Assign(month, Int(0))),
        Range(Ref(month), 0, 11, "month out of range"),
        new IrDeclare(day, Field(Ref(given), 2)),
        If(Equal(Ref(day), Int(0)), Assign(day, Int(1))),
        Range(Ref(day), 0, 31, "day of month out of range"),
        Range(Field(Ref(given), 3), 0, 23, "hour out of range"),
        Range(Field(Ref(given), 4), 0, 59, "minute out of range"),
        Range(Field(Ref(given), 5), 0, 61, "seconds out of range"),
        If(Less(Field(Ref(given), 6), Int(0)), Raise(IrExceptionClass.ArgumentException, "day of week out of range")),
        new IrDeclare(yday, Field(Ref(given), 7)),
        If(Equal(Ref(yday), Int(-1)), Assign(yday, Int(0))),
        Range(Ref(yday), 0, 365, "day of year out of range"),
        Return(MakeStruct(StructTime, [
          Field(Ref(given), 0), Ref(month), Ref(day), Field(Ref(given), 3), Field(Ref(given), 4), Field(Ref(given), 5),
          Field(Ref(given), 6), Ref(yday), Field(Ref(given), 8), Field(Ref(given), 9)])));
    });

  /// <summary>A number of at least a count of digits, padded with zeros, as C's <c>%0Nd</c> writes one that is not negative.</summary>
  public IrCall TimeDigits(IrExpr value, int width)
    => this.Call($"PyTimeDigits{width}", IrType.String, [value], made => {
      var (n, text) = (Local("n", IrType.I64), Local("text", IrType.String));
      return Function(made, IrType.String, [n], [text],
        new IrDeclare(text, Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Ref(n))),
        new IrWhile(Less(Convert(IrType.I64, Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, Ref(text))), Int(width)),
          Block(Assign(text, Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, new IrStrConst("0"), Ref(text))))),
        Return(Ref(text)));
    });

  /// <summary>A name of the C locale: the weekday from Sunday (<c>%a</c>, <c>%A</c>) or the month from 0 (<c>%b</c>, <c>%B</c>).</summary>
  public IrCall TimeName(IrExpr index, bool month, bool full)
    => this.Call($"PyTime{(month ? "Month" : "Day")}{(full ? "Name" : "Abbreviation")}", IrType.String, [index], made => {
      var at = Local("i", IrType.I64);
      var names = month ? full ? _monthNames : _monthAbbreviations : full ? _dayNames : _dayAbbreviations;
      return Function(made, IrType.String, [at], [], Return(Lookup<string>(Ref(at), names, name => new IrStrConst(name))));
    });

  /// <summary><c>%z</c>: the offset of a <c>struct tm</c> as glibc writes it, <c>+hhmm</c> or <c>-hhmm</c> in whole minutes.</summary>
  public IrCall TimeZoneOffset(IrExpr offset)
    => this.Call("PyTimeZoneOffset", IrType.String, [offset], made => {
      var (off, minutes) = (Local("offset", IrType.I64), Local("minutes", IrType.I64));
      return Function(made, IrType.String, [off], [minutes],
        new IrDeclare(minutes, Over(Choose(Less(Ref(off), Int(0)), Minus(Int(0), Ref(off)), Ref(off)), Int(60))),
        Return(Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, Choose(Less(Ref(off), Int(0)), new IrStrConst("-"), new IrStrConst("+")),
          this.TimeDigits(Plus(Times(Over(Ref(minutes), Int(60)), Int(100)), Remainder(Ref(minutes), 60)), 4))));
    });

  /// <summary>CPython's <c>_asctime</c> of a checked <c>struct tm</c>: <c>"Sun Jul  5 09:08:07 2026"</c>.</summary>
  public IrCall Asctime(IrExpr tm)
    => this.Call("PyAsctime", IrType.String, [tm], made => {
      var given = Local("tm", StructTime);
      var day = Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Field(Ref(given), 2));
      return Function(made, IrType.String, [given], [],
        Return(Intrinsic(IrIntrinsicOp.StrConcat, IrType.String,
          this.TimeName(Field(Ref(given), 6), false, false), new IrStrConst(" "), this.TimeName(Field(Ref(given), 1), true, false),
          Choose(Less(Field(Ref(given), 2), Int(10)), new IrStrConst("  "), new IrStrConst(" ")), day, new IrStrConst(" "),
          this.TimeDigits(Field(Ref(given), 3), 2), new IrStrConst(":"), this.TimeDigits(Field(Ref(given), 4), 2), new IrStrConst(":"),
          this.TimeDigits(Field(Ref(given), 5), 2), new IrStrConst(" "), Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Plus(Field(Ref(given), 0), Int(1900))))));
    });

  /// <summary>
  /// gnulib's <c>ydhms_diff</c>: (YEAR1-YDAY1 HOUR1:MIN1:SEC1) - (YEAR0-YDAY0 HOUR0:MIN0:SEC0) in seconds,
  /// years from 1900 and days of the year from 0, counting the leap days between them.
  /// </summary>
  private IrCall YdhmsDiff(IReadOnlyList<IrExpr> values)
    => this.Call("PyYdhmsDiff", IrType.I64, values, made => {
      var parameters = new[] { "year1", "yday1", "hour1", "min1", "sec1", "year0", "yday0", "hour0", "min0", "sec0" }.Select(name => Local(name, IrType.I64)).ToArray();
      var (a4, b4, a100, b100) = (Local("a4", IrType.I64), Local("b4", IrType.I64), Local("a100", IrType.I64), Local("b100", IrType.I64));
      IrExpr Shr(IrExpr value, int bits) => Binary(IrBinaryOp.ShiftRight, value, Int32(bits));
      IrExpr Leaps4(IrLocal year) => Minus(Plus(Shr(Ref(year), 2), Int(1900 >> 2)), One(Equal(Binary(IrBinaryOp.And, Ref(year), Int(3)), Int(0))));
      IrExpr Leaps100(IrLocal four) => Minus(Over(Plus(Ref(four), One(Less(Ref(four), Int(0)))), Int(25)), One(Less(Ref(four), Int(0))));
      var days = Plus(Plus(Times(Int(365), Minus(Ref(parameters[0]), Ref(parameters[5]))), Minus(Ref(parameters[1]), Ref(parameters[6]))),
        Plus(Minus(Minus(Ref(a4), Ref(b4)), Minus(Ref(a100), Ref(b100))), Minus(Shr(Ref(a100), 2), Shr(Ref(b100), 2))));
      var hours = Minus(Plus(Times(Int(24), days), Ref(parameters[2])), Ref(parameters[7]));
      var minutes = Minus(Plus(Times(Int(60), hours), Ref(parameters[3])), Ref(parameters[8]));
      return Function(made, IrType.I64, parameters, [a4, b4, a100, b100],
        new IrDeclare(a4, Leaps4(parameters[0])),
        new IrDeclare(b4, Leaps4(parameters[5])),
        new IrDeclare(a100, Leaps100(a4)),
        new IrDeclare(b100, Leaps100(b4)),
        Return(Minus(Plus(Times(Int(60), minutes), Ref(parameters[4])), Ref(parameters[9]))));
    });

  /// <summary>
  /// <c>mktime</c> of a <c>struct tm</c>: glibc's <c>__mktime_internal</c> (gnulib <c>lib/mktime.c</c>),
  /// which starts from the offset the last call found, kept in the <paramref name="cache"/> of the
  /// program as glibc keeps <c>localtime_offset</c>, and probes the local time of its guess until the
  /// fields agree, at most six times. Oscillating about a skipped hour it settles as gnulib does, by the
  /// zone's DST flag of the probes (#2077): with no flag asked for, on a time that keeps daylight time
  /// unless the earlier probe did not; with one, on the time whose flag differs from it. A match whose
  /// flag is not the one asked for takes the offset of the nearest time that has it, probed a week at a
  /// time for up to seven years either side as glibc 2.44 probes (gnulib's own <c>mktime</c> stops at a
  /// year), and where none has it, an hour of daylight time.
  /// </summary>
  public IrCall Mktime(IrExpr tm, IrGlobal cache)
    => this.Call("PyMktime", IrType.F64, [tm], made => {
      var given = Local("tm", StructTime);
      var (monRemainder, negative, year, yday, sec, guess, t0, t, t1, t2, dst2, probes, broken, dt, isDst) = (
        Local("mon_remainder", IrType.I64), Local("negative", IrType.I64), Local("year", IrType.I64), Local("yday", IrType.I64), Local("sec", IrType.I64),
        Local("negative_offset_guess", IrType.I64), Local("t0", IrType.I64), Local("t", IrType.I64), Local("t1", IrType.I64), Local("t2", IrType.I64),
        Local("dst2", IrType.Bool), Local("probes", IrType.I64), Local("local", StructTime), Local("dt", IrType.I64), Local("isdst", IrType.Bool));
      var (wanted, found, delta, direction, ot, gt) = (Local("wanted", IrType.I64), Local("found", IrType.Bool), Local("delta", IrType.I64),
        Local("direction", IrType.I64), Local("ot", IrType.I64), Local("gt", IrType.I64));
      IrExpr Requested(IrExpr year0, IrExpr yday0, IrExpr hour0, IrExpr min0, IrExpr sec0)
        => this.YdhmsDiff([Ref(year), Ref(yday), Field(Ref(given), 3), Field(Ref(given), 4), Ref(sec), year0, yday0, hour0, min0, sec0]);
      IrExpr Diff(IrLocal local) => Requested(Minus(Field(Ref(local), 0), Int(1900)), Minus(Field(Ref(local), 7), Int(1)), Field(Ref(local), 3), Field(Ref(local), 4), Field(Ref(local), 5));
      // glibc's struct tm, whose tm_year does not wrap as CPython's struct_time does.
      IrExpr Broken(IrExpr instant) => this.TimeFields(Plus(instant, this.TimeLocalOffset(instant)), Int(0), this.TimeLocalOffset(instant));
      // isdst_differ: one flag zero and the other positive, neither negative.
      IrExpr Differs(IrExpr flag) => And(Binary(IrBinaryOp.GreaterOrEqual, Ref(wanted), Int(0)), Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.NotEqual, Ref(wanted), Int(0)), flag));
      var leapDays = Lookup<long>(Plus(Ref(monRemainder), Times(Int(12), Ref(negative))), _leapMonthDays, Int);
      var commonDays = Lookup<long>(Plus(Ref(monRemainder), Times(Int(12), Ref(negative))), _monthDays, Int);
      // glibc 2.44's bound: half the longest run of one flag in TZDB 2021e whose difference is not an hour, and a stride.
      const long Stride = 601200, Bound = 457243209 / 2 + Stride;
      return Function(made, IrType.F64, [given], [monRemainder, negative, year, yday, sec, guess, t0, t, t1, t2, dst2, probes, broken, dt, isDst, wanted, found, delta, direction, ot, gt],
        new IrDeclare(wanted, Field(Ref(given), PyStructTime.IsDst)),
        new IrDeclare(monRemainder, Remainder(Field(Ref(given), 1), 12)),
        new IrDeclare(negative, One(Less(Ref(monRemainder), Int(0)))),
        new IrDeclare(year, Plus(Field(Ref(given), 0), Minus(Over(Field(Ref(given), 1), Int(12)), Ref(negative)))),
        new IrDeclare(yday, Plus(Minus(Choose(Leap(Plus(Ref(year), Int(1900))), leapDays, commonDays), Int(1)), Field(Ref(given), 2))),
        new IrDeclare(sec, Field(Ref(given), 5)),
        If(Less(Ref(sec), Int(0)), Assign(sec, Int(0))),
        If(Greater(Ref(sec), Int(59)), Assign(sec, Int(59))),
        new IrDeclare(guess, Minus(Int(0), new IrGlobalRef(cache))),
        new IrDeclare(t0, Requested(Int(70), Int(0), Int(0), Int(0), Ref(guess))),
        new IrDeclare(t, Ref(t0)),
        new IrDeclare(t1, Ref(t0)),
        new IrDeclare(t2, Ref(t0)),
        new IrDeclare(dst2, Bool(false)),
        new IrDeclare(probes, Int(6)),
        new IrDeclare(broken, MakeStruct(StructTime, Enumerable.Repeat<IrExpr>(Int(0), 10))),
        new IrDeclare(dt, Int(0)),
        new IrDeclare(isDst, Bool(false)),
        new IrDeclare(found, Bool(false)),
        new IrWhile(Bool(true), Block(
          Assign(t, this.TimeRanged(Ref(t))),
          Assign(broken, Broken(Ref(t))),
          Assign(isDst, this.TimeLocalIsDst(Ref(t))),
          Assign(dt, Diff(broken)),
          If(Equal(Ref(dt), Int(0)), new IrBreak()),
          // Oscillating between two times about a skipped hour: gnulib's choice by the flags of the probes.
          If(And(And(Equal(Ref(t), Ref(t1)), Binary(IrBinaryOp.NotEqual, Ref(t), Ref(t2))),
            Choose(Less(Ref(wanted), Int(0)), Or(Not(Ref(dst2)), Ref(isDst)), Binary(IrBinaryOp.NotEqual, Binary(IrBinaryOp.NotEqual, Ref(wanted), Int(0)), Ref(isDst)))),
            Block(Assign(found, Bool(true)), new IrBreak())),
          Assign(probes, Minus(Ref(probes), Int(1))),
          If(Equal(Ref(probes), Int(0)), Raise(IrExceptionClass.OverflowException, MktimeOverflow)),
          Assign(t1, Ref(t2)),
          Assign(t2, Ref(t)),
          Assign(t, Plus(Ref(t), Ref(dt))),
          Assign(dst2, Ref(isDst)))),
        // A match whose flag is not the one asked for: the offset of the nearest probe that has it.
        If(And(Not(Ref(found)), Differs(Ref(isDst))), Block(
          new IrDeclare(delta, Int(Stride)),
          new IrDeclare(direction, Int(-1)),
          new IrDeclare(ot, Int(0)),
          new IrDeclare(gt, Int(0)),
          new IrWhile(And(Not(Ref(found)), Less(Ref(delta), Int(Bound))), Block(
            Assign(direction, Int(-1)),
            new IrWhile(And(Not(Ref(found)), Binary(IrBinaryOp.LessOrEqual, Ref(direction), Int(1))), Block(
              Assign(ot, this.TimeRanged(Plus(Ref(t), Times(Ref(delta), Ref(direction))))),
              If(Not(Differs(this.TimeLocalIsDst(Ref(ot)))), Block(
                Assign(broken, Broken(Ref(ot))),
                Assign(gt, Plus(Ref(ot), Diff(broken))),
                If(this.TimeFits(Ref(gt)), Block(
                  Assign(t, Ref(gt)),
                  Assign(broken, Broken(Ref(gt))),
                  Assign(found, Bool(true)))))),
              Assign(direction, Plus(Ref(direction), Int(2))))),
            Assign(delta, Plus(Ref(delta), Int(Stride))))),
          // None nearby: an hour of daylight time, earlier for a flag asked for, later for none.
          If(Not(Ref(found)), Block(
            Assign(t, Plus(Ref(t), Choose(Equal(Ref(wanted), Int(0)), Int(3600), Int(-3600)))),
            If(Not(this.TimeFits(Ref(t))), Raise(IrExceptionClass.OverflowException, MktimeOverflow)))))),
        If(Not(Ref(found)), Assign(broken, Broken(Ref(t)))),
        new IrGlobalAssign(cache, Minus(Minus(Ref(t), Ref(t0)), Ref(guess))),
        // The seconds asked for rather than those clamped into a minute, at an instant localtime takes.
        If(Binary(IrBinaryOp.NotEqual, Field(Ref(given), 5), Field(Ref(broken), 5)), Block(
          Assign(t, Plus(Ref(t), Minus(Field(Ref(given), 5), Ref(sec)))),
          If(Not(this.TimeFits(Ref(t))), Raise(IrExceptionClass.OverflowException, MktimeOverflow)))),
        Return(Convert(IrType.F64, Ref(t))));
    });

  /// <summary>Whether <c>localtime</c> takes an instant: its local year one C's <c>int</c> <c>tm_year</c> holds.</summary>
  private IrCall TimeFits(IrExpr seconds)
    => this.Call("PyTimeFits", IrType.Bool, [seconds], made => {
      var (t, local) = (Local("t", IrType.I64), Local("local", IrType.I64));
      return Function(made, IrType.Bool, [t], [local],
        new IrDeclare(local, Plus(Ref(t), this.TimeLocalOffset(Ref(t)))),
        Return(And(Binary(IrBinaryOp.GreaterOrEqual, Ref(local), Int(FirstSecond)), Binary(IrBinaryOp.LessOrEqual, Ref(local), Int(LastSecond)))));
    });

  /// <summary>
  /// gnulib's <c>ranged_convert</c>: an instant <c>localtime</c> takes is itself; for one it does not,
  /// the last instant towards 0 that it takes, found by halving the distance as <c>long_int_avg</c>
  /// does, and <c>OverflowError</c> where halving finds none.
  /// </summary>
  private IrCall TimeRanged(IrExpr seconds)
    => this.Call("PyTimeRanged", IrType.I64, [seconds], made => {
      var (t, ok, bad, mid, found) = (Local("t", IrType.I64), Local("ok", IrType.I64), Local("bad", IrType.I64), Local("mid", IrType.I64), Local("found", IrType.Bool));
      IrExpr Odd(IrExpr value) => Equal(FloorModulo(value, 2), Int(1));
      return Function(made, IrType.I64, [t], [ok, bad, mid, found],
        If(this.TimeFits(Ref(t)), Return(Ref(t))),
        new IrDeclare(ok, Int(0)),
        new IrDeclare(bad, Ref(t)),
        new IrDeclare(mid, Int(0)),
        new IrDeclare(found, Bool(false)),
        new IrWhile(Bool(true), Block(
          Assign(mid, Plus(Plus(FloorOver(Ref(ok), 2), FloorOver(Ref(bad), 2)), One(Or(Odd(Ref(ok)), Odd(Ref(bad)))))),
          If(Or(Equal(Ref(mid), Ref(ok)), Equal(Ref(mid), Ref(bad))), new IrBreak()),
          new IrIf(this.TimeFits(Ref(mid)), Block(Assign(ok, Ref(mid)), Assign(found, Bool(true))), Block(Assign(bad, Ref(mid)))))),
        If(Not(Ref(found)), Raise(IrExceptionClass.OverflowException, MktimeOverflow)),
        Return(Ref(ok)));
    });

  /// <summary>The directives of <c>strftime</c> the import writes: C89's that the C locale fixes, glibc's <c>%z</c>, and <c>%Z</c> of a time that names its zone (#2077).</summary>
  public const string StrftimeDirectives = "aAbBdHIjmMpSUwWyYzZ%";

  private readonly Dictionary<string, int> _formats = new(System.StringComparer.Ordinal);

  /// <summary>
  /// <c>strftime</c> of a format split into its literal text and its directives, of a checked
  /// <c>struct tm</c>, each directive as glibc writes it in the C locale; <c>%Z</c> writes the zone given.
  /// </summary>
  public IrCall Strftime(IrExpr tm, string format, IReadOnlyList<(string Text, bool IsDirective)> pieces, IrExpr? zone = null) {
    if (!this._formats.TryGetValue(format, out var index))
      this._formats[format] = index = this._formats.Count + 1;

    return this.Call($"PyStrftime{index}", IrType.String, zone is null ? [tm] : [tm, zone], made => {
      var (given, named) = (Local("tm", StructTime), Local("zone", IrType.String));
      IrExpr At(int field) => Field(Ref(given), field);
      IrExpr Text(IrExpr value) => Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, value);
      IrExpr Directive(char directive) => directive switch {
        'a' or 'A' => this.TimeName(At(6), false, directive == 'A'),
        'b' or 'B' => this.TimeName(At(1), true, directive == 'B'),
        'd' => this.TimeDigits(At(2), 2),
        'H' => this.TimeDigits(At(3), 2),
        'I' => this.TimeDigits(Choose(Equal(Remainder(At(3), 12), Int(0)), Int(12), Remainder(At(3), 12)), 2),
        'j' => this.TimeDigits(Plus(At(7), Int(1)), 3),
        'm' => this.TimeDigits(Plus(At(1), Int(1)), 2),
        'M' => this.TimeDigits(At(4), 2),
        'p' => Choose(Less(At(3), Int(12)), new IrStrConst("AM"), new IrStrConst("PM")),
        'S' => this.TimeDigits(At(5), 2),
        'U' => this.TimeDigits(Over(Plus(Minus(At(7), At(6)), Int(7)), Int(7)), 2),
        'W' => this.TimeDigits(Over(Plus(Minus(At(7), Remainder(Plus(At(6), Int(6)), 7)), Int(7)), Int(7)), 2),
        'w' => Text(At(6)),
        'y' => this.TimeDigits(FloorModulo(Plus(At(0), Int(1900)), 100), 2),
        'Y' => Text(Plus(At(0), Int(1900))),
        'z' => this.TimeZoneOffset(At(PyStructTime.GmtOff)),
        'Z' => Ref(named),
        _ => new IrStrConst("%")
      };
      IrExpr[] parts = [.. pieces.Select(piece => piece.IsDirective ? Directive(piece.Text[0]) : new IrStrConst(piece.Text))];
      return Function(made, IrType.String, zone is null ? [given] : [given, named], [], Return(parts.Length switch {
        0 => new IrStrConst(""),
        1 => parts[0],
        _ => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts)
      }));
    });
  }

  /// <summary><c>strftime</c> with <c>%Z</c> of a <c>struct_time</c> that names its zone (#2077): a local time's abbreviation, or gmtime's <c>GMT</c>.</summary>
  public IrCall StrftimeZoned(IrExpr time, string format, IReadOnlyList<(string Text, bool IsDirective)> pieces, bool local) {
    if (!this._formats.TryGetValue(format, out var index))
      this._formats[format] = index = this._formats.Count + 1;

    return this.Call($"PyStrftime{index}{(local ? "Local" : "Utc")}", IrType.String, [time], made => {
      var given = Local("t", StructTime);
      var zone = local ? this.TimeZoneOf(Ref(given)) : (IrExpr)new IrStrConst("GMT");
      return Function(made, IrType.String, [given], [], Return(this.Strftime(this.TimeChecked(this.TimeTuple(Ref(given))), format, pieces, zone)));
    });
  }

  /// <summary>The text of a <c>struct_time</c>, as CPython's <c>repr</c> and <c>str</c> write it: its nine fields by name.</summary>
  public IrCall StructTimeText(IrExpr time)
    => this.Call("PyStructTimeText", IrType.String, [time], made => {
      var given = Local("t", StructTime);
      var parts = new List<IrExpr> { new IrStrConst("time.struct_time(") };
      for (var index = 0; index < PyStructTime.Fields.Count; index++) {
        parts.Add(new IrStrConst((index == 0 ? "" : ", ") + PyStructTime.Fields[index] + "="));
        parts.Add(Intrinsic(IrIntrinsicOp.FormatEcma, IrType.String, Field(Ref(given), index)));
      }

      parts.Add(new IrStrConst(")"));
      return Function(made, IrType.String, [given], [], Return(Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts)));
    });

  /// <summary>
  /// A format of <c>strftime</c> split into literal text and directives; <see langword="null"/> and the
  /// directive the import does not write - one the C locale does not fix, a flag or a width,
  /// a <c>%</c> that ends the format - where there is one.
  /// </summary>
  public static (IReadOnlyList<(string Text, bool IsDirective)>? Pieces, string? Refused) StrftimePieces(string format) {
    var pieces = new List<(string, bool)>();
    var text = new System.Text.StringBuilder();
    for (var at = 0; at < format.Length; at++) {
      if (format[at] != '%') {
        text.Append(format[at]);
        continue;
      }

      if (at + 1 == format.Length || !StrftimeDirectives.Contains(format[at + 1], System.StringComparison.Ordinal))
        return (null, at + 1 == format.Length ? "%" : format.Substring(at, char.IsSurrogate(format[at + 1]) && at + 2 < format.Length ? 3 : 2));

      if (text.Length > 0)
        pieces.Add((text.ToString(), false));

      text.Clear();
      pieces.Add((format[++at].ToString(), true));
    }

    if (text.Length > 0)
      pieces.Add((text.ToString(), false));

    return (pieces, null);
  }

}
