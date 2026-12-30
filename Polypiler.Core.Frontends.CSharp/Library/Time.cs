// SPDX-License-Identifier: MIT
// DateTime and TimeSpan of .NET (#4206), converted from its runtime: what needs no clock, no time zone, no calendar and no
// text. The C# frontend compiles this file beside a source that names them, without the members the source does not use.
using System;

namespace System;

public enum DateTimeKind { Unspecified, Utc, Local }

public enum DayOfWeek { Sunday, Monday, Tuesday, Wednesday, Thursday, Friday, Saturday }

public readonly struct TimeSpan {
  public const long TicksPerMillisecond = 10_000;
  public const long TicksPerSecond = 10_000_000;
  public const long TicksPerMinute = 600_000_000;
  public const long TicksPerHour = 36_000_000_000;
  public const long TicksPerDay = 864_000_000_000;

  public readonly long Ticks;

  public TimeSpan(long ticks) => this.Ticks = ticks;

  public TimeSpan(int hours, int minutes, int seconds) => this.Ticks = OfSeconds(hours * 3600L + minutes * 60L + seconds).Ticks;

  public TimeSpan(int days, int hours, int minutes, int seconds) => this.Ticks = OfMilliseconds((days * 86400L + hours * 3600L + minutes * 60L + seconds) * 1000).Ticks;

  public TimeSpan(int days, int hours, int minutes, int seconds, int milliseconds)
    => this.Ticks = OfMilliseconds((days * 86400L + hours * 3600L + minutes * 60L + seconds) * 1000 + milliseconds).Ticks;

  public static TimeSpan Zero => new(0);

  public static TimeSpan MinValue => new(long.MinValue);

  public static TimeSpan MaxValue => new(long.MaxValue);

  public int Days => (int)(this.Ticks / TicksPerDay);

  public int Hours => (int)(this.Ticks / TicksPerHour % 24);

  public int Minutes => (int)(this.Ticks / TicksPerMinute % 60);

  public int Seconds => (int)(this.Ticks / TicksPerSecond % 60);

  public int Milliseconds => (int)(this.Ticks / TicksPerMillisecond % 1000);

  public double TotalDays => (double)this.Ticks / TicksPerDay;

  public double TotalHours => (double)this.Ticks / TicksPerHour;

  public double TotalMinutes => (double)this.Ticks / TicksPerMinute;

  public double TotalSeconds => (double)this.Ticks / TicksPerSecond;

  public double TotalMilliseconds => Math.Clamp((double)this.Ticks / TicksPerMillisecond, -922337203685477.0, 922337203685477.0);

  private static TimeSpan OfUnits(long units, long ticksPerUnit, long limit) {
    if (units > limit || units < -limit)
      throw new ArgumentOutOfRangeException(null, "TimeSpan overflowed because the duration is too long.");

    return new(units * ticksPerUnit);
  }

  private static TimeSpan OfSeconds(long seconds) => OfUnits(seconds, TicksPerSecond, long.MaxValue / TicksPerSecond);

  private static TimeSpan OfMilliseconds(long milliseconds) => OfUnits(milliseconds, TicksPerMillisecond, long.MaxValue / TicksPerMillisecond);

  private static TimeSpan OfInterval(double value, double scale) {
    if (double.IsNaN(value))
      throw new ArgumentException("TimeSpan does not accept floating point Not-a-Number values.");

    var ticks = value * scale;
    if (ticks > long.MaxValue || ticks < long.MinValue || double.IsNaN(ticks))
      throw new OverflowException("TimeSpan overflowed because the duration is too long.");

    return ticks == long.MaxValue ? MaxValue : new((long)ticks);
  }

  public static TimeSpan FromTicks(long value) => new(value);

  public static TimeSpan FromDays(int days) => OfUnits(days, TicksPerDay, long.MaxValue / TicksPerDay);

  public static TimeSpan FromDays(double value) => OfInterval(value, TicksPerDay);

  public static TimeSpan FromHours(int hours) => OfUnits(hours, TicksPerHour, long.MaxValue / TicksPerHour);

  public static TimeSpan FromHours(double value) => OfInterval(value, TicksPerHour);

  public static TimeSpan FromMinutes(long minutes) => OfUnits(minutes, TicksPerMinute, long.MaxValue / TicksPerMinute);

  public static TimeSpan FromMinutes(double value) => OfInterval(value, TicksPerMinute);

  public static TimeSpan FromSeconds(long seconds) => OfSeconds(seconds);

  public static TimeSpan FromSeconds(double value) => OfInterval(value, TicksPerSecond);

  public static TimeSpan FromMilliseconds(long milliseconds) => OfMilliseconds(milliseconds);

  public static TimeSpan FromMilliseconds(double value) => OfInterval(value, TicksPerMillisecond);

  public TimeSpan Add(TimeSpan ts) => this + ts;

  public TimeSpan Subtract(TimeSpan ts) => this - ts;

  public TimeSpan Negate() => -this;

  public TimeSpan Duration() {
    if (this.Ticks == long.MinValue)
      throw new OverflowException("The duration cannot be returned for TimeSpan.MinValue because the absolute value of TimeSpan.MinValue exceeds the value of TimeSpan.MaxValue.");

    return new(this.Ticks >= 0 ? this.Ticks : -this.Ticks);
  }

  public int CompareTo(TimeSpan value) => this.Ticks < value.Ticks ? -1 : this.Ticks > value.Ticks ? 1 : 0;

  public bool Equals(TimeSpan obj) => this.Ticks == obj.Ticks;

  public static TimeSpan operator -(TimeSpan t) {
    if (t.Ticks == long.MinValue)
      throw new OverflowException("Negating the minimum value of a twos complement number is invalid.");

    return new(-t.Ticks);
  }

  public static TimeSpan operator +(TimeSpan t1, TimeSpan t2) {
    var result = unchecked(t1.Ticks + t2.Ticks);
    if (((t1.Ticks ^ result) & (t2.Ticks ^ result)) < 0)
      throw new OverflowException("TimeSpan overflowed because the duration is too long.");

    return new(result);
  }

  public static TimeSpan operator -(TimeSpan t1, TimeSpan t2) {
    var result = unchecked(t1.Ticks - t2.Ticks);
    if (((t1.Ticks ^ t2.Ticks) & (t1.Ticks ^ result)) < 0)
      throw new OverflowException("TimeSpan overflowed because the duration is too long.");

    return new(result);
  }

  public static bool operator ==(TimeSpan t1, TimeSpan t2) => t1.Ticks == t2.Ticks;

  public static bool operator !=(TimeSpan t1, TimeSpan t2) => t1.Ticks != t2.Ticks;

  public static bool operator <(TimeSpan t1, TimeSpan t2) => t1.Ticks < t2.Ticks;

  public static bool operator <=(TimeSpan t1, TimeSpan t2) => t1.Ticks <= t2.Ticks;

  public static bool operator >(TimeSpan t1, TimeSpan t2) => t1.Ticks > t2.Ticks;

  public static bool operator >=(TimeSpan t1, TimeSpan t2) => t1.Ticks >= t2.Ticks;
}

public readonly struct DateTime {
  private const long MaxTicks = 3_155_378_975_999_999_999;
  private const long FileTimeOffset = 504_911_232_000_000_000;
  private const long UnixEpochTicks = 621_355_968_000_000_000;
  private const long TicksPer6Hours = 216_000_000_000;
  private const uint DaysPer4Years = 1461;
  private const uint DaysPer400Years = 146097;

  // Euclidean affine functions, C. Neri and L. Schneider: 2^32 / 1461 rounded up, and four times that.
  private const uint EafMultiplier = 2_939_745;
  private const uint EafDivider = 11_758_980;

  private static ReadOnlySpan<ushort> DaysToMonth365 => [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365];

  private static ReadOnlySpan<ushort> DaysToMonth366 => [0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335, 366];

  public readonly long Ticks;
  public readonly DateTimeKind Kind;

  public DateTime(long ticks) : this(ticks, DateTimeKind.Unspecified) { }

  public DateTime(long ticks, DateTimeKind kind) {
    if ((ulong)ticks > MaxTicks)
      throw new ArgumentOutOfRangeException(nameof(ticks), "Ticks must be between DateTime.MinValue.Ticks and DateTime.MaxValue.Ticks.");

    this.Ticks = ticks;
    this.Kind = Checked(kind);
  }

  public DateTime(int year, int month, int day) {
    this.Ticks = OfDate(year, month, day);
    this.Kind = DateTimeKind.Unspecified;
  }

  public DateTime(int year, int month, int day, int hour, int minute, int second) : this(year, month, day, hour, minute, second, DateTimeKind.Unspecified) { }

  public DateTime(int year, int month, int day, int hour, int minute, int second, DateTimeKind kind) {
    this.Kind = Checked(kind);
    this.Ticks = OfDate(year, month, day) + OfTime(hour, minute, second);
  }

  public DateTime(int year, int month, int day, int hour, int minute, int second, int millisecond) : this(year, month, day, hour, minute, second, millisecond, DateTimeKind.Unspecified) { }

  public DateTime(int year, int month, int day, int hour, int minute, int second, int millisecond, DateTimeKind kind) {
    this.Kind = Checked(kind);
    var ticks = OfDate(year, month, day) + OfTime(hour, minute, second);
    if ((uint)millisecond >= 1000)
      throw new ArgumentOutOfRangeException(nameof(millisecond), "Valid values are between 0 and 999, inclusive.");

    this.Ticks = ticks + millisecond * TimeSpan.TicksPerMillisecond;
  }

  public static DateTime MinValue => default;

  public static DateTime MaxValue => new(MaxTicks);

  public static DateTime UnixEpoch => new(UnixEpochTicks, DateTimeKind.Utc);

  public DateTime Date => new(this.Ticks / TimeSpan.TicksPerDay * TimeSpan.TicksPerDay, this.Kind);

  public TimeSpan TimeOfDay => new(this.Ticks % TimeSpan.TicksPerDay);

  public int Year {
    get {
      var quarters = (uint)(this.Ticks / TicksPer6Hours) | 3;
      return 1 + (int)(100 * (quarters / DaysPer400Years) + (quarters % DaysPer400Years | 3) / DaysPer4Years);
    }
  }

  public int Month {
    get {
      var month = (int)(MonthAndDay(this.Ticks) >> 16);
      return month > 12 ? month - 12 : month;
    }
  }

  public int Day => (int)((ushort)MonthAndDay(this.Ticks) / 2141u) + 1;

  public int Hour => (int)(this.Ticks / TimeSpan.TicksPerHour % 24);

  public int Minute => (int)(this.Ticks / TimeSpan.TicksPerMinute % 60);

  public int Second => (int)(this.Ticks / TimeSpan.TicksPerSecond % 60);

  public int Millisecond => (int)(this.Ticks / TimeSpan.TicksPerMillisecond % 1000);

  public DayOfWeek DayOfWeek => (DayOfWeek)(int)((this.Ticks / TimeSpan.TicksPerDay + 1) % 7);

  public int DayOfYear => 1 + (int)(unchecked((((uint)(this.Ticks / TicksPer6Hours) | 3) % DaysPer400Years | 3) * EafMultiplier) / EafDivider);

  private static DateTimeKind Checked(DateTimeKind kind) {
    if ((uint)kind > 2)
      throw new ArgumentException("Invalid DateTimeKind value.", nameof(kind));

    return kind;
  }

  // The month of a year that begins in March, 3 to 14, above 16 bits that hold 2141 times the day in it.
  private static uint MonthAndDay(long ticks) {
    var quarters = (((uint)(ticks / TicksPer6Hours) | 3) + 1224) % DaysPer400Years | 3;
    return 2141 * (unchecked(quarters * EafMultiplier) / EafDivider) + 197913;
  }

  private static uint DaysToYear(int year) {
    var y = (uint)year - 1;
    var cent = y / 100;
    return y * DaysPer4Years / 4 - cent + cent / 4;
  }

  private static uint DaysTo(int year, int months) => IsLeapYear(year) ? DaysToMonth366[months] : DaysToMonth365[months];

  private static long OfDate(int year, int month, int day) {
    if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1 || (uint)day > DaysTo(year, month) - DaysTo(year, month - 1))
      throw new ArgumentOutOfRangeException(null, "Year, Month, and Day parameters describe an un-representable DateTime.");

    return (DaysToYear(year) + DaysTo(year, month - 1) + (uint)day - 1) * TimeSpan.TicksPerDay;
  }

  private static long OfTime(int hour, int minute, int second) {
    if ((uint)hour >= 24 || (uint)minute >= 60 || (uint)second >= 60)
      throw new ArgumentOutOfRangeException(null, "Hour, Minute, and Second parameters describe an un-representable DateTime.");

    return (hour * 3600 + minute * 60 + second) * TimeSpan.TicksPerSecond;
  }

  public static bool IsLeapYear(int year) {
    if (year < 1 || year > 9999)
      throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 1 and 9999.");

    return (year & 3) == 0 && ((year & 15) == 0 || year % 25 != 0);
  }

  public static int DaysInMonth(int year, int month) {
    if (month < 1 || month > 12)
      throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between one and twelve.");

    return (int)(DaysTo(year, month) - DaysTo(year, month - 1));
  }

  public static DateTime SpecifyKind(DateTime value, DateTimeKind kind) => new(value.Ticks, kind);

  public static DateTime FromFileTimeUtc(long fileTime) {
    if ((ulong)fileTime > MaxTicks - FileTimeOffset)
      throw new ArgumentOutOfRangeException(nameof(fileTime), "Not a valid Win32 FileTime.");

    return new(fileTime + FileTimeOffset, DateTimeKind.Utc);
  }

  private DateTime AddUnits(double value, long limit, long ticksPerUnit) {
    if (Math.Abs(value) > limit)
      throw new ArgumentOutOfRangeException(nameof(value), "Value to add was out of range.");

    var whole = Math.Truncate(value);
    return this.AddTicks((long)whole * ticksPerUnit + (long)((value - whole) * ticksPerUnit));
  }

  public DateTime AddTicks(long value) {
    var ticks = unchecked(this.Ticks + value);
    if ((ulong)ticks > MaxTicks)
      throw new ArgumentOutOfRangeException(nameof(value), "The added or subtracted value results in an un-representable DateTime.");

    return new(ticks, this.Kind);
  }

  public DateTime AddDays(double value) => this.AddUnits(value, MaxTicks / TimeSpan.TicksPerDay, TimeSpan.TicksPerDay);

  public DateTime AddHours(double value) => this.AddUnits(value, MaxTicks / TimeSpan.TicksPerHour, TimeSpan.TicksPerHour);

  public DateTime AddMinutes(double value) => this.AddUnits(value, MaxTicks / TimeSpan.TicksPerMinute, TimeSpan.TicksPerMinute);

  public DateTime AddSeconds(double value) => this.AddUnits(value, MaxTicks / TimeSpan.TicksPerSecond, TimeSpan.TicksPerSecond);

  public DateTime AddMilliseconds(double value) => this.AddUnits(value, MaxTicks / TimeSpan.TicksPerMillisecond, TimeSpan.TicksPerMillisecond);

  public DateTime AddMonths(int months) {
    if (months < -120000 || months > 120000)
      throw new ArgumentOutOfRangeException(nameof(months), "Months value must be between +/-120000.");

    var month = this.Year * 12 + this.Month - 1 + months;
    var year = month / 12;
    if (month < 12 || year > 9999)
      throw new ArgumentOutOfRangeException(nameof(months), "The added or subtracted value results in an un-representable DateTime.");

    month = month % 12 + 1;
    var day = Math.Min(this.Day, (int)(DaysTo(year, month) - DaysTo(year, month - 1)));
    return new(OfDate(year, month, day) + this.Ticks % TimeSpan.TicksPerDay, this.Kind);
  }

  public DateTime AddYears(int value) {
    if (value < -10000 || value > 10000)
      throw new ArgumentOutOfRangeException(nameof(value), "Years value must be between +/-10000.");

    var year = this.Year + value;
    if (year < 1 || year > 9999)
      throw new ArgumentOutOfRangeException(nameof(value), "The added or subtracted value results in an un-representable DateTime.");

    return this.AddMonths(value * 12);
  }

  public DateTime Add(TimeSpan value) => this.AddTicks(value.Ticks);

  public DateTime Subtract(TimeSpan value) => this.AddTicks(unchecked(-value.Ticks));

  public TimeSpan Subtract(DateTime value) => new(this.Ticks - value.Ticks);

  public int CompareTo(DateTime value) => this.Ticks < value.Ticks ? -1 : this.Ticks > value.Ticks ? 1 : 0;

  public static int Compare(DateTime t1, DateTime t2) => t1.CompareTo(t2);

  public bool Equals(DateTime value) => this.Ticks == value.Ticks;

  public static DateTime operator +(DateTime d, TimeSpan t) {
    var ticks = unchecked(d.Ticks + t.Ticks);
    if ((ulong)ticks > MaxTicks)
      throw new ArgumentOutOfRangeException(nameof(t), "The added or subtracted value results in an un-representable DateTime.");

    return new(ticks, d.Kind);
  }

  public static DateTime operator -(DateTime d, TimeSpan t) {
    var ticks = unchecked(d.Ticks - t.Ticks);
    if ((ulong)ticks > MaxTicks)
      throw new ArgumentOutOfRangeException(nameof(t), "The added or subtracted value results in an un-representable DateTime.");

    return new(ticks, d.Kind);
  }

  public static TimeSpan operator -(DateTime d1, DateTime d2) => new(d1.Ticks - d2.Ticks);

  public static bool operator ==(DateTime d1, DateTime d2) => d1.Ticks == d2.Ticks;

  public static bool operator !=(DateTime d1, DateTime d2) => d1.Ticks != d2.Ticks;

  public static bool operator <(DateTime t1, DateTime t2) => t1.Ticks < t2.Ticks;

  public static bool operator <=(DateTime t1, DateTime t2) => t1.Ticks <= t2.Ticks;

  public static bool operator >(DateTime t1, DateTime t2) => t1.Ticks > t2.Ticks;

  public static bool operator >=(DateTime t1, DateTime t2) => t1.Ticks >= t2.Ticks;
}
