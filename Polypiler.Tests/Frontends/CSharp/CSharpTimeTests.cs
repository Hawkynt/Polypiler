using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>DateTime</c> and <c>TimeSpan</c> as structs the module declares (#4206), against the C# compiler's build
/// of the same source, which uses the types of .NET.
/// </summary>
[TestFixture]
public sealed class CSharpTimeTests {

  /// <summary>Notes every part of a time, <c>D</c>, and of a duration, <c>S</c>, and the message of the exception that ends the body.</summary>
  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    public static class Snippet {
      static int _h;
      static void T(long v) { _h = unchecked(_h * 31 + (int)(v ^ v >> 32)); }
      static void T(bool v) { T(v ? 1 : 2); }
      static void T(double v) { T(BitConverter.DoubleToInt64Bits(v)); }
      static void D(DateTime t) { T(t.Ticks); T((int)t.Kind); }
      static void S(TimeSpan s) { T(s.Ticks); }
      static void G(int n) { {{body}} }
      public static int F(int n) {
        _h = 17;
        try {
          G(n);
        } catch (ArgumentException e) {
          T(-2);
          foreach (var c in e.Message)
            if (c != '\r')
              T(c);
        } catch (OverflowException e) {
          T(-3);
          foreach (var c in e.Message)
            T(c);
        }
        return _h;
      }
    }
    """;

  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Caveats, Does.Contain(CSharpFrontend.DateTime));
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: every part of days all over the range, first and last days of months, years, centuries and the 400 years among them.</summary>
  [TestCase("T(d.Year); T(d.Month); T(d.Day);"), TestCase("T((int)d.DayOfWeek); T(d.DayOfYear);"), TestCase("D(d.Date); S(d.TimeOfDay);"), TestCase("T(d.Hour); T(d.Minute); T(d.Second); T(d.Millisecond);")]
  public void Parts_AreThoseOfDotNet(string parts) => AgreesWithDotNet(
    $"for (var i = 0; i < 40; ++i) {{ var d = new DateTime((n + i) * 864000000000L + i % 3 * 431999999999L + i * 10007, DateTimeKind.Utc); {parts} }}",
    [0, 1, 20, 339, 365, 1441, 1461, 36505, 36524, 73030, 109554, 146078, 146097, 584388, 693577, 719162, 730100, 730179, 3652019, .. Enumerable.Range(1, 12).Select(index => index * 286331)]);

  /// <summary>Test design 2: the constructors of parts on, inside and outside the limit of each.</summary>
  [TestCase("D(new DateTime(n, 2, 28));", -1, 0, 1, 4, 9999, 10000), TestCase("D(new DateTime(2023, n, 1));", 0, 1, 2, 11, 12, 13)]
  [TestCase("D(new DateTime(2023, 4, n));", -1, 0, 1, 30, 31), TestCase("D(new DateTime(n, 2, 29));", 4, 100, 400, 1900, 2000, 2023, 2024), TestCase("D(new DateTime(2023, 12, n)); D(new DateTime(2023, 1, n));", 0, 1, 31, 32)]
  [TestCase("D(new DateTime(2023, 4, 5, n, 0, 0));", -1, 0, 23, 24), TestCase("D(new DateTime(2023, 4, 5, 6, n, 0));", -1, 0, 59, 60), TestCase("D(new DateTime(2023, 4, 5, 6, 7, n));", -1, 0, 59, 60, 61)]
  [TestCase("D(new DateTime(2023, 4, 5, 6, 7, 8, n));", -1, 0, 999, 1000), TestCase("D(new DateTime(2023, 4, 5, 6, 7, 8, (DateTimeKind)n));", -1, 0, 1, 2, 3), TestCase("D(new DateTime(2023, 4, 5, 6, 7, 8, 9, (DateTimeKind)n));", -1, 0, 2, 3)]
  [TestCase("D(new DateTime(2023, 13, 5, 6, 7, 8, 1000, (DateTimeKind)n));", 0, 3), TestCase("D(new DateTime(2023, 13, 5, 6, 7, 8, (DateTimeKind)n));", 0, 3)]
  [TestCase("D(new DateTime(n)); D(new DateTime(DateTime.MaxValue.Ticks + n));", -1, 0, 1), TestCase("D(new DateTime(n, DateTimeKind.Local)); D(new DateTime(-1L, (DateTimeKind)3));", -1, 0), TestCase("D(DateTime.SpecifyKind(new DateTime(5), (DateTimeKind)n));", -1, 0, 1, 2, 3)]
  [TestCase("T(DateTime.DaysInMonth(2023, n));", 0, 1, 2, 4, 12, 13), TestCase("T(DateTime.DaysInMonth(n, 2)); T(DateTime.IsLeapYear(n));", 0, 1, 4, 100, 400, 1900, 9999, 10000), TestCase("D(DateTime.FromFileTimeUtc(n * 1000000007L)); D(DateTime.FromFileTimeUtc(2650467743999999998L + n));", -1, 0, 1, 2)]
  public void Limits_AreThoseOfDotNet(string body, params int[] numbers) => AgreesWithDotNet(body, numbers);

  /// <summary>Test design 3: what is added in each unit, whole, broken, negative, too much and not a number.</summary>
  [Test]
  public void Add_IsThatOfDotNet([Values("Days", "Hours", "Minutes", "Seconds", "Milliseconds")] string unit, [Values("n", "n * 0.37", "n * 1e7", "n * 1e13", "double.NaN")] string value)
    => AgreesWithDotNet($"var d = new DateTime(2000, 2, 29, 13, 14, 15, DateTimeKind.Local); D(d.Add{unit}({value}));", -1000003, -400, -1, 0, 1, 7, 365, 99991);

  /// <summary>Test design 3: months and years, which end on a day the month has.</summary>
  [TestCase("D(new DateTime(2000, 2, 29, 1, 2, 3).AddMonths(n));", -24001, -24000, -23989, -23988, -13, -12, -1, 0, 1, 10, 11, 12, 48, 95998, 95999, 120000, 120001), TestCase("D(new DateTime(2023, 1, 31).AddMonths(n));", -11, -2, 1, 2, 3, 11, 13), TestCase("D(new DateTime(2023, 12, 31).AddMonths(-n));", -120001, 1, 11, 12, 13)]
  [TestCase("D(new DateTime(2000, 2, 29, 1, 2, 3, DateTimeKind.Utc).AddYears(n));", -10001, -10000, -2000, -1999, -100, -4, -1, 0, 1, 4, 7999, 8000, 10001), TestCase("D(DateTime.MinValue.AddTicks(n)); D(DateTime.MaxValue.AddTicks(-n)); D(DateTime.MaxValue.AddTicks(n));", 0, 1)]
  [TestCase("D(DateTime.MaxValue.AddTicks(long.MaxValue - n));", 0, 1)]
  public void Months_EndOnADayTheyHave(string body, params int[] numbers) => AgreesWithDotNet(body, numbers);

  /// <summary>Test design 3 and 4: times and durations against each other.</summary>
  [TestCase("var a = new DateTime(2020, 1, 1); var b = a.AddDays(n); S(b - a); S(a.Subtract(b)); T((b - a).TotalHours); T(a < b); T(a <= b); T(a > b); T(a >= b); T(a == b); T(a != b); T(a.CompareTo(b)); T(DateTime.Compare(b, a)); T(a.Equals(b));")]
  [TestCase("var a = DateTime.SpecifyKind(DateTime.UnixEpoch, DateTimeKind.Local); T(a == DateTime.UnixEpoch); T(a.Equals(DateTime.UnixEpoch)); T(a.CompareTo(DateTime.UnixEpoch));")]
  [TestCase("var s = TimeSpan.FromHours(n * 731); var a = new DateTime(1, 3, 1); D(a + s); D(a.Add(s)); D(a - s);"), TestCase("D(new DateTime(1, 3, 1).Subtract(TimeSpan.FromDays(n * 40)));"), TestCase("D(new DateTime(1, 3, 1).Add(new TimeSpan(n * -60, 0, 0, 0)));"), TestCase("var d = DateTime.MaxValue; D(n > 0 ? d - TimeSpan.MinValue : d + TimeSpan.MaxValue);")]
  [TestCase("var s = new TimeSpan(n, 25, -61, 3); S(s); T(s.Days); T(s.Hours); T(s.Minutes); T(s.Seconds); T(s.TotalDays); T(s.TotalMinutes); T(s.TotalSeconds); T(s.TotalMilliseconds);"), TestCase("S(new TimeSpan(n, 70, 80)); S(new TimeSpan(n, 1, 2, 3, -4)); T(new TimeSpan(n, 1, 2, 3, -4).Milliseconds);")]
  [TestCase("var a = TimeSpan.FromMinutes(n); var b = new TimeSpan(5); S(a + b); S(a.Add(b)); S(a - b); S(a.Subtract(b)); S(-a); S(a.Negate()); S(a.Duration()); T(a < b); T(a <= b); T(a > b); T(a >= b); T(a == b); T(a != b); T(a.CompareTo(b)); T(a.Equals(b)); T(a.CompareTo(a));")]
  [TestCase("S(TimeSpan.FromDays(n)); S(TimeSpan.FromHours(n)); S(TimeSpan.FromMinutes(n)); S(TimeSpan.FromSeconds(n)); S(TimeSpan.FromMilliseconds(n)); S(TimeSpan.FromTicks(n)); S(TimeSpan.Zero);")]
  [TestCase("S(TimeSpan.FromDays(n * 0.7)); S(TimeSpan.FromHours(n * 0.7)); S(TimeSpan.FromMinutes(n * 0.7)); S(TimeSpan.FromSeconds(n * 0.7)); S(TimeSpan.FromMilliseconds(n * 0.7));")]
  [TestCase("T(TimeSpan.MaxValue.TotalMilliseconds); T(TimeSpan.MinValue.TotalMilliseconds); S(TimeSpan.MaxValue + new TimeSpan(-n));"), TestCase("S(TimeSpan.MinValue - new TimeSpan(n));"), TestCase("S(TimeSpan.MinValue + new TimeSpan(n - 1));"), TestCase("S(TimeSpan.MaxValue - new TimeSpan(-n));"), TestCase("S(-(TimeSpan.MinValue + new TimeSpan(n + 1)));"), TestCase("S((TimeSpan.MinValue + new TimeSpan(n + 1)).Duration());")]
  [TestCase("S(TimeSpan.FromDays(10675198 + n)); S(TimeSpan.FromDays(-10675198 - n));"), TestCase("S(TimeSpan.FromSeconds(922337203684 + n));"), TestCase("S(TimeSpan.FromSeconds(n * 1e12));"), TestCase("S(TimeSpan.FromDays(n > 0 ? double.NaN : 1.5));"), TestCase("S(new TimeSpan(10675198 + n, 0, 0, 0));")]
  public void Durations_AreThoseOfDotNet(string body) => AgreesWithDotNet(body, -1, 0, 1, 2, 3);

  /// <summary>Test design 1: a time wherever a value is held.</summary>
  [TestCase("DateTime? d = n > 0 ? new DateTime(n) : null; T(d.HasValue); T(d == null); D(d ?? DateTime.UnixEpoch); if (d is not null) D(d.Value); if (d.HasValue) D(d.Value);")]
  [TestCase("var a = new DateTime[3]; a[1] = new DateTime(n + 5); foreach (var d in a) D(d); var l = new List<DateTime> { a[1], default }; l.Add(DateTime.MaxValue); foreach (var d in l) D(d);")]
  [TestCase("var e = new Entry { Name = \"a\", Made = new DateTime(2020 + n, 1, 1), Took = TimeSpan.FromSeconds(n) }; D(e.Made); S(e.Took); T(e.Changed == null); e.Changed = e.Made + e.Took; D(e.Changed.Value); } sealed class Entry { public string Name = \"\"; public DateTime Made { get; init; } public DateTime? Changed { get; set; } public TimeSpan Took;")]
  [TestCase("var e = Of(n); D(e.When); T(e.Size); static (DateTime When, int Size) Of(int v) => (new DateTime(v + 9), v);")]
  public void Time_IsHeldLikeAnyStruct(string body) => AgreesWithDotNet(body, -1, 0, 1, 2);

  /// <summary>Test design 6: the module has the members its source uses, and what those use.</summary>
  [TestCase("public static long F(int n) => new DateTime(n).Ticks;", "DateTime", "DateTime_Checked DateTime_Create DateTime_Create_2 F")]
  [TestCase("public static TimeSpan F(int n) => TimeSpan.FromTicks(n);", "TimeSpan", "F TimeSpan_FromTicks")]
  [TestCase("public static bool F(DateTime a, DateTime b) => a < b;", "DateTime", "DateTime_op_LessThan0 F")]
  public void Module_HasWhatItsSourceUses(string method, string types, string functions) {
    var module = PrototypeFixture.Import("S.cs", $"using System; public static class S {{ {method} }}");
    Assert.Multiple(() => {
      Assert.That(module.Types.OfType<IrStructType>().Select(type => type.Name), Is.EquivalentTo(types.Split(' ')));
      Assert.That(string.Join(' ', module.Functions.Select(function => function.Name).Order(System.StringComparer.Ordinal)), Is.EqualTo(functions));
      Assert.That(module.Caveats, Is.EqualTo(new[] { CSharpFrontend.DateTime }));
    });
  }

  /// <summary>Test design 6: a source with a type or a text of that name gets no struct of the module.</summary>
  [TestCase("public static class S { public static string F() => \"DateTime\"; }"), TestCase("public struct TimeSpan { public int A; } public static class S { public static int F(TimeSpan t) => t.A; }")]
  public void OtherNames_AreNoTimes(string source) => Assert.That(PrototypeFixture.Import("S.cs", source).Caveats, Is.Empty);

  /// <summary>Test design 5: what needs a clock, a time zone, a calendar or a text is refused by its name in .NET.</summary>
  [TestCase("DateTime.Now.Year", "System.DateTime.Now"), TestCase("DateTime.UtcNow.Year", "System.DateTime.UtcNow"), TestCase("DateTime.Today.Year", "System.DateTime.Today"), TestCase("new DateTime(n).ToLocalTime().Year", "System.DateTime.ToLocalTime"), TestCase("new DateTime(n).ToUniversalTime().Year", "System.DateTime.ToUniversalTime"), TestCase("(int)new DateTime(n).ToFileTimeUtc()", "System.DateTime.ToFileTimeUtc")]
  [TestCase("DateTime.Parse(\"1\").Year", "System.DateTime.Parse"), TestCase("new DateTime(n).ToString(\"yyyy\").Length", "System.DateTime.ToString"), TestCase("TimeSpan.Parse(\"1\").Days", "System.TimeSpan.Parse"), TestCase("new DateTimeOffset(new DateTime(n)).Year", "'System.DateTime'"), TestCase("((Func<DateTime, DateTimeOffset>)(d => d))(default).Year", "'d as System.DateTimeOffset'")]
  [TestCase("new System.Collections.Generic.Dictionary<DateTime, int>().Count", "a key that is DateTime")]
  public void Clock_IsRefused(string value, string named) {
    var result = CSharpFrontend.Import("S.cs", $"using System; public static class S {{ public static int F(int n) => {value}; }}");
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.All.EqualTo(CSharpFrontend.Unsupported));
      Assert.That(string.Join('\n', result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain(named));
    });
  }

  /// <summary>Test design 5: the kind of a time is no part of its equality in .NET, and is a field here.</summary>
  [TestCase("public readonly record struct R(DateTime T, int N); public static class S { public static bool F(R a, R b) => a == b; }", "the equality of R"), TestCase("public readonly record struct Q(DateTime T); public readonly record struct R(Q T); public static class S { public static bool F(R a, R b) => a.Equals(b); }", "the equality of R")]
  [TestCase("public sealed record R(DateTime T, R Next); public static class S { public static bool F(R a, R b) => a == b; }", "the equality of R"), TestCase("public sealed record R(DateTime T); public static class S { public static bool F(R a, R b) => a.Equals(b); }", "the equality of R")]
  [TestCase("public static class S { public static bool F(System.Collections.Generic.List<DateTime> a, DateTime b) => a.Contains(b); }", "DateTime"), TestCase("public static class S { public static bool F(DateTime? a, DateTime b) => a == b; }", "a lifted operator of a struct")]
  public void FieldWiseEquality_IsRefused(string source, string named) {
    var result = CSharpFrontend.Import("S.cs", "using System; " + source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.One.Contains(named));
  }

  /// <summary>Records without a time, or with a duration alone, are compared as before.</summary>
  [TestCase("public readonly record struct R(TimeSpan T, int N); public static class S { public static bool F(R a, R b) => a == b; }"), TestCase("public sealed record R(int T, R Next); public static class S { public static bool F(R a, R b) => a == b; }")]
  public void OtherRecords_AreCompared(string source) => Assert.That(CSharpFrontend.Import("S.cs", "using System; " + source).Diagnostics, Is.Empty);

  /// <summary>The C# written back computes what the source does.</summary>
  [Test]
  public void WrittenBack_AgreesWithTheSource() {
    var source = Source("var d = new DateTime(1980 + (n >> 9), (n >> 5) & 15, n & 31, 23, 59, 58).AddSeconds(n); D(d); T(d.Year * 372 + d.Month * 31 + d.Day); T((d - DateTime.UnixEpoch).TotalSeconds);");
    var module = PrototypeFixture.Import("Snippet.cs", source);
    var (built, written) = (GeneratedCSharp.Compile(source, false), GeneratedCSharp.Compile(CSharpEmitter.Emit(module).Single().Content, true));
    foreach (var number in new[] { 33, 10332, 10333, 20862, 61343 }) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }
  }

}
