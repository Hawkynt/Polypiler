using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.time.LocalDateTime.of(…).toInstant(ZoneOffset.UTC).toEpochMilli()</c> (#3828): the milliseconds since
/// 1970-01-01T00:00Z of a date and time of the proleptic Gregorian calendar, read in UTC, as the Java SE API
/// defines them. A field out of its range throws the <c>DateTimeException</c> the JDK throws, with its message, and
/// milliseconds a long cannot hold the <c>ArithmeticException</c> of its exact multiplication.
/// The count of days is Howard Hinnant's <c>days_from_civil</c> ("chrono-Compatible Low-Level Date Algorithms").
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>
  /// Whether an expression names a class of <c>java.time</c>: by its full name, or imported by name or with the
  /// package. A variable or a property of the first name hides it, as does a class or an object of the program: one
  /// nested around the body always, one at the top of a file only a class imported with the package.
  /// </summary>
  private bool IsJavaTime(KExpression expression, string name) => expression switch {
    KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "time" }, Name: var named } => named == name && this.JavaIsThePackage,
    KName { Name: var named } => named == name && this.Scope.Find(name) is null && !this.IsValueName(name) && this.TypeNamed(name) switch {
      null => this._imports.Any(import => import == "java.time." + name || import == "java.time.*"),
      { Outer.Outer: null } => this._imports.Contains("java.time." + name),
      _ => false
    },
    _ => false
  };

  /// <summary>
  /// <c>LocalDateTime.of(year, month, day, hour, minute[, second]).toInstant(ZoneOffset.UTC).toEpochMilli()</c> as
  /// one call of a function of the module; <see langword="null"/> where the call is no such chain.
  /// </summary>
  private IrExpr? EpochMilli(KMember member, KCall call) {
    if (member.Name != "toEpochMilli" || call.Arguments.Count != 0 || call.Trailing is not null
        || member.Receiver is not KCall { Callee: KMember { Name: "toInstant", Receiver: KCall { Callee: KMember { Name: "of" } of } local }, Arguments: [KMember { Name: "UTC" } zone], Trailing: null }
        || !this.IsJavaTime(zone.Receiver, "ZoneOffset") || !this.IsJavaTime(((KMember)local.Callee).Receiver, "LocalDateTime"))
      return null;

    if (local.Arguments.Count is not (5 or 6) || local.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, of, "LocalDateTime.of but of a year, a month, a day, an hour, a minute and a second as numbers is outside the imported subset");

    var fields = local.Arguments.Select(argument => this.Coerce(this.Expression(argument, IrType.I32), IrType.I32, argument)).ToList();
    if (fields.Count == 5)
      fields.Add(new IrConst(IrType.I32, 0));

    return new IrCall(this.EpochMilliHelper(), IrType.I64, fields);
  }

  /// <summary>The function of the module that checks the fields of a date and time and counts its milliseconds since the epoch.</summary>
  private string EpochMilliHelper() => this.Helper("java epoch milli", IrType.I64,
    [new IrLocal("year", IrType.I32), new IrLocal("month", IrType.I32), new IrLocal("day", IrType.I32), new IrLocal("hour", IrType.I32), new IrLocal("minute", IrType.I32), new IrLocal("second", IrType.I32)],
    parameters => {
      IrExpr Field(int index) => Local(parameters[index]);
      IrExpr Int(int value) => new IrConst(IrType.I32, value);
      IrExpr Long(long value) => new IrConst(IrType.I64, value);
      IrExpr Wide(IrExpr value) => new IrConvert(IrType.I64, value);
      IrExpr Text(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [value]);
      IrStmt Fail(IrExpr message) => new IrThrow(this.NewException(IrExceptionClass.Exception, message));

      // "Invalid value for MonthOfYear (valid values 1 - 12): 13", as ChronoField.checkValidValue words it.
      // The day of month's range is the JDK's, whose smallest largest value is 28: "1 - 28/31".
      IrStmt Range(int index, string field, int low, int high, string? spelled = null) => new IrIf(
        Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Less, Field(index), Int(low)), Binary(IrBinaryOp.Greater, Field(index), Int(high))),
        new IrBlock([Fail(Concat(new IrStrConst($"Invalid value for {field} (valid values {spelled ?? $"{low} - {high}"}): "), Text(Field(index))))]), null);

      var leap = new IrLocal("leap", IrType.Bool);
      var length = new IrLocal("length", IrType.I32);
      var shifted = new IrLocal("shifted", IrType.I64);
      var era = new IrLocal("era", IrType.I64);
      var ofEra = new IrLocal("ofEra", IrType.I64);
      var ofYear = new IrLocal("ofYear", IrType.I64);
      var days = new IrLocal("days", IrType.I64);
      var seconds = new IrLocal("seconds", IrType.I64);
      IrExpr Divisible(IrExpr value, int by) => Binary(IrBinaryOp.Equal, Binary(IrBinaryOp.Remainder, value, Int(by)), Int(0));
      IrExpr MonthIs(params int[] months) => months.Select(month => Binary(IrBinaryOp.Equal, Field(1), Int(month)))
        .Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));
      // The months a day of 29 to 31 can be past the end of, by the JDK's upper-case names.
      IrExpr MonthName() => new IrConditional(Binary(IrBinaryOp.Equal, Field(1), Int(2)), new IrStrConst("FEBRUARY"),
        new IrConditional(Binary(IrBinaryOp.Equal, Field(1), Int(4)), new IrStrConst("APRIL"),
          new IrConditional(Binary(IrBinaryOp.Equal, Field(1), Int(6)), new IrStrConst("JUNE"),
            new IrConditional(Binary(IrBinaryOp.Equal, Field(1), Int(9)), new IrStrConst("SEPTEMBER"), new IrStrConst("NOVEMBER")))));
      var february = Binary(IrBinaryOp.Equal, Field(1), Int(2));
      return [
        Range(0, "Year", -999_999_999, 999_999_999),
        Range(1, "MonthOfYear", 1, 12),
        Range(2, "DayOfMonth", 1, 31, "1 - 28/31"),
        new IrDeclare(leap, Binary(IrBinaryOp.LogicalAnd, Divisible(Field(0), 4),
          Binary(IrBinaryOp.LogicalOr, Not(Divisible(Field(0), 100)), Divisible(Field(0), 400)))),
        new IrDeclare(length, new IrConditional(february, new IrConditional(Local(leap), Int(29), Int(28)),
          new IrConditional(MonthIs(4, 6, 9, 11), Int(30), Int(31)))),
        // "Invalid date 'February 29' as '2023' is not a leap year" and "Invalid date 'APRIL 31'", as LocalDate.create words them.
        new IrIf(Binary(IrBinaryOp.Greater, Field(2), Local(length)), new IrBlock([
          Fail(new IrConditional(Binary(IrBinaryOp.LogicalAnd, february, Binary(IrBinaryOp.Equal, Field(2), Int(29))),
            Concat(new IrStrConst("Invalid date 'February 29' as '"), Text(Field(0)), new IrStrConst("' is not a leap year")),
            Concat(new IrStrConst("Invalid date '"), MonthName(), new IrStrConst(" "), Text(Field(2)), new IrStrConst("'"))))
        ]), null),
        // LocalDate.of checks the date before LocalTime.of checks the time.
        Range(3, "HourOfDay", 0, 23),
        Range(4, "MinuteOfHour", 0, 59),
        Range(5, "SecondOfMinute", 0, 59),
        // days_from_civil: the year from March on, its era of 400 years, the year and the day in the era.
        new IrDeclare(shifted, Binary(IrBinaryOp.Subtract, Wide(Field(0)), new IrConditional(Binary(IrBinaryOp.LessOrEqual, Field(1), Int(2)), Long(1), Long(0)))),
        new IrDeclare(era, Binary(IrBinaryOp.Divide,
          new IrConditional(Binary(IrBinaryOp.GreaterOrEqual, Local(shifted), Long(0)), Local(shifted), Binary(IrBinaryOp.Subtract, Local(shifted), Long(399))), Long(400))),
        new IrDeclare(ofEra, Binary(IrBinaryOp.Subtract, Local(shifted), Binary(IrBinaryOp.Multiply, Local(era), Long(400)))),
        new IrDeclare(ofYear, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Divide,
          Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Long(153),
            Wide(Binary(IrBinaryOp.Add, Field(1), new IrConditional(Binary(IrBinaryOp.Greater, Field(1), Int(2)), Int(-3), Int(9))))), Long(2)), Long(5)),
          Wide(Binary(IrBinaryOp.Subtract, Field(2), Int(1))))),
        new IrDeclare(days, Binary(IrBinaryOp.Subtract, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(era), Long(146_097)),
          Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Subtract, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(ofEra), Long(365)),
            Binary(IrBinaryOp.Divide, Local(ofEra), Long(4))), Binary(IrBinaryOp.Divide, Local(ofEra), Long(100))), Local(ofYear))), Long(719_468))),
        new IrDeclare(seconds, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Binary(IrBinaryOp.Add,
          Binary(IrBinaryOp.Multiply, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(days), Long(24)), Wide(Field(3))), Long(60)),
          Wide(Field(4))), Long(60)), Wide(Field(5)))),
        // Instant.toEpochMilli multiplies exactly: seconds whose milliseconds pass a long throw "long overflow".
        new IrIf(Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Greater, Local(seconds), Long(long.MaxValue / 1000)), Binary(IrBinaryOp.Less, Local(seconds), Long(long.MinValue / 1000))),
          new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArithmeticException, "long overflow"))]), null),
        new IrReturn(Binary(IrBinaryOp.Multiply, Local(seconds), Long(1000)))
      ];
    });
}
