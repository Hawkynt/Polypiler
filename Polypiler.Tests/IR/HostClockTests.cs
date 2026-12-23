using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The clock of the IR (#2067, ADR 0010): the wall clock and the monotonic clock in nanoseconds, the
/// offset of the host's zone at an instant and the sleep, run by the interpreter against a fixed host,
/// checked by the verifier, kept by the module format, and written by C# and JavaScript (#2068).
/// </summary>
[TestFixture]
public sealed class HostClockTests {

  private const long Second = 1_000_000_000;

  /// <summary>2026-01-02T03:04:05.25Z, the wall clock of the fixed host unless a test gives another.</summary>
  private const long Default = 1767323045250000000;

  /// <summary>2026-03-29T01:00Z, where Europe/Berlin goes from +01:00 to +02:00 (CPython 3.14's zoneinfo).</summary>
  private const long Spring = 1774746000 * Second;

  /// <summary>2026-10-25T01:00Z, where Europe/Berlin goes back from +02:00 to +01:00 (CPython 3.14's zoneinfo).</summary>
  private const long Autumn = 1792890000 * Second;

  /// <summary>Europe/Berlin in 2026: +01:00, +02:00 from the spring transition, +01:00 again from the autumn one.</summary>
  private static readonly IReadOnlyList<(long From, long Offset)> _berlin = [(long.MinValue, 3600), (Spring, 7200), (Autumn, 3600)];

  private static IrConst L(long value) => new(IrType.I64, value);

  private static FixedHost Host(IReadOnlyList<(long From, long Offset)>? zone = null) => new([], new Dictionary<string, string>()) { Zone = [.. zone ?? []] };

  /// <summary>
  /// The module of the clock: <c>Local</c> is the local time of one reading of the wall clock,
  /// <c>Offset(t)</c> the offset at an instant, <c>Slept(n)</c> what the monotonic clock advanced over a
  /// sleep of <c>n</c>, and <c>Wall</c> and <c>Monotonic</c> one reading each.
  /// </summary>
  internal static IrModule Clock() {
    var reading = new IrLocal("w", IrType.I64);
    var instant = new IrLocal("t", IrType.I64);
    var nanoseconds = new IrLocal("n", IrType.I64);
    var before = new IrLocal("before", IrType.I64);
    var local = new IrFunction("Local", true, IrType.I64, [], [reading], new IrBlock([
      new IrDeclare(reading, IrHost.Of(IrHostOp.WallClock)),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(reading),
        new IrBinary(IrBinaryOp.Multiply, IrHost.Of(IrHostOp.LocalOffset, new IrLocalRef(reading)), L(Second))))
    ]));
    var offset = new IrFunction("Offset", true, IrType.I64, [instant], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.LocalOffset, new IrLocalRef(instant)))]));
    var slept = new IrFunction("Slept", true, IrType.I64, [nanoseconds], [before], new IrBlock([
      new IrDeclare(before, IrHost.Of(IrHostOp.MonotonicClock)),
      new IrExprStmt(IrHost.Of(IrHostOp.Sleep, new IrLocalRef(nanoseconds))),
      new IrReturn(new IrBinary(IrBinaryOp.Subtract, IrHost.Of(IrHostOp.MonotonicClock), new IrLocalRef(before)))
    ]));
    var wall = new IrFunction("Wall", true, IrType.I64, [], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.WallClock))]));
    var monotonic = new IrFunction("Monotonic", true, IrType.I64, [], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.MonotonicClock))]));
    return new IrModule("HostClock", [local, offset, slept, wall, monotonic]);
  }

  /// <summary>
  /// Europe/Dublin about 2026 (CPython 3.14's zoneinfo): IST is the standard time of summer, GMT the
  /// daylight time of winter, flagged so by the zone file although its offset is the lower one.
  /// </summary>
  private static readonly IReadOnlyList<IrZoneType> _dublin = [
    new(long.MinValue, 0, true, "GMT"), new(Spring, 3600, false, "IST"), new(Autumn, 0, true, "GMT")
  ];

  /// <summary>
  /// The module of the zone's type record (#2077): <c>IsDst(t)</c> and <c>Abbreviation(t)</c> of an
  /// instant.
  /// </summary>
  internal static IrModule Zone() {
    var instant = new IrLocal("t", IrType.I64);
    var dst = new IrFunction("IsDst", true, IrType.Bool, [instant], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.LocalIsDst, new IrLocalRef(instant)))]));
    var abbreviation = new IrFunction("Abbreviation", true, IrType.String, [instant], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.LocalAbbreviation, new IrLocalRef(instant)))]));
    return new IrModule("HostZone", [dst, abbreviation]);
  }

  private static object? Call(IrModule module, FixedHost host, string function, params object[] arguments) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return IrInterpreter.InstantiateHosted(module, host).Call(function, arguments);
  }

  [Test]
  public void LocalTime_IsTheWallClockPlusTheOffsetOfItsInstant()
    => Assert.That(Call(Clock(), Host(_berlin), "Local"), Is.EqualTo(Default + 3600 * Second));

  [TestCase(Spring - 1, 3600)]
  [TestCase(Spring, 7200)]
  [TestCase(Autumn - 1, 7200)]
  [TestCase(Autumn, 3600)]
  [TestCase(long.MinValue, 3600)]
  [TestCase(long.MaxValue, 3600)]
  public void TheOffset_ChangesExactlyAtATransition(long instant, long offset)
    => Assert.That(Call(Clock(), Host(_berlin), "Offset", instant), Is.EqualTo(offset));

  [Test]
  public void BeforeTheFirstTransition_TheOffsetIsZero()
    => Assert.That(Call(Clock(), Host([(Spring, 7200)]), "Offset", Spring - 1), Is.Zero);

  [TestCase(Spring - 1, true, "GMT")]
  [TestCase(Spring, false, "IST")]
  [TestCase(Autumn - 1, false, "IST")]
  [TestCase(Autumn, true, "GMT")]
  [TestCase(long.MinValue, true, "GMT")]
  [TestCase(long.MaxValue, true, "GMT")]
  public void TheTypeRecord_ChangesExactlyAtATransition(long instant, bool dst, string abbreviation) {
    var host = new FixedHost([], new Dictionary<string, string>()) { Zone = _dublin };
    Assert.That((Call(Zone(), host, "IsDst", instant), Call(Zone(), host, "Abbreviation", instant)), Is.EqualTo(((object)dst, (object)abbreviation)));
  }

  [Test]
  public void BeforeTheFirstTransition_TheTypeIsUniversal() {
    var host = new FixedHost([], new Dictionary<string, string>()) { Zone = [new(Spring, 3600, true, "IST")] };
    Assert.That((Call(Zone(), host, "IsDst", Spring - 1), Call(Zone(), host, "Abbreviation", Spring - 1)), Is.EqualTo(((object)false, (object)"UTC")));
  }

  [Test]
  public void AnOffsetGiven_IsAStandardTypeOfUniversalName()
    => Assert.That((IrZoneType)(Spring, 7200), Is.EqualTo(new IrZoneType(Spring, 7200, false, "UTC")));

  [Test]
  public void WithoutAZone_LocalTimeIsUniversal()
    => Assert.That(Call(Clock(), Host(), "Local"), Is.EqualTo(Default));

  [Test]
  public void TheClocks_AreTheFixedHostsDefaults() {
    var host = Host();
    Assert.That((Call(Clock(), host, "Wall"), Call(Clock(), host, "Monotonic")), Is.EqualTo(((object)Default, (object)0L)));
  }

  [Test]
  public void TheClocks_AreWhatTheTestGives() {
    var host = new FixedHost([], new Dictionary<string, string>()) { WallClock = 5, MonotonicClock = 7 };
    Assert.That((Call(Clock(), host, "Wall"), Call(Clock(), host, "Monotonic")), Is.EqualTo(((object)5L, (object)7L)));
  }

  [Test]
  public void ASleep_AdvancesBothClocksAndIsRecorded() {
    var host = Host();
    Assert.That(Call(Clock(), host, "Slept", Second / 2), Is.EqualTo(Second / 2));
    Assert.That((host.WallClock, host.MonotonicClock, host.Slept), Is.EqualTo((Default + Second / 2, Second / 2, new[] { Second / 2 })));
  }

  [TestCase(0L)]
  [TestCase(-1L)]
  [TestCase(long.MinValue)]
  public void ASleepOfNoTimeOrLess_LeavesTheClocks(long nanoseconds) {
    var host = Host();
    Assert.That(Call(Clock(), host, "Slept", nanoseconds), Is.Zero);
    Assert.That((host.WallClock, host.Slept), Is.EqualTo((Default, new[] { 0L })));
  }

  private static IReadOnlyList<string> Problems(IrStmt statement)
    => [.. IrVerifier.Verify(new IrModule("Bad", [new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([statement, new IrReturn(null)]))])).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheVerifier_RefusesAnOffsetWithoutAnInstant()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.LocalOffset, IrType.I64, []))), Has.Some.Contains("HostLocalOffset takes 1 operands, not 0"));

  [Test]
  public void TheVerifier_RefusesAnOffsetOfAnInt32()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.LocalOffset, IrType.I64, [new IrConst(IrType.I32, 1)]))), Has.Some.Contains("HostLocalOffset of a i32, expected a i64"));

  [Test]
  public void TheVerifier_RefusesASleepWithoutACount()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.Sleep, IrType.Void, []))), Has.Some.Contains("HostSleep takes 1 operands, not 0"));

  [Test]
  public void TheVerifier_RefusesAFlagWithoutAnInstant()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.LocalIsDst, IrType.Bool, []))), Has.Some.Contains("HostLocalIsDst takes 1 operands, not 0"));

  [Test]
  public void TheVerifier_RefusesAnAbbreviationOfAnInt32()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.LocalAbbreviation, IrType.String, [new IrConst(IrType.I32, 1)]))), Has.Some.Contains("HostLocalAbbreviation of a i32, expected a i64"));

  [Test]
  public void TheVerifier_RefusesAnAbbreviationOfAnotherType()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.LocalAbbreviation, IrType.I64, [L(1)]))), Has.Some.Contains("HostLocalAbbreviation has the type i64, expected str"));

  [Test]
  public void TheVerifier_AcceptsTheTypeRecord()
    => Assert.That(IrVerifier.Verify(Zone()), Is.Empty);

  [Test]
  public void TheModuleFormat_KeepsTheTypeRecord() {
    var host = new FixedHost([], new Dictionary<string, string>()) { Zone = _dublin };
    var read = IrModuleFormat.Read(IrModuleFormat.Write(Zone()));
    Assert.That((Call(read, host, "IsDst", Spring), Call(read, host, "Abbreviation", Spring)), Is.EqualTo(((object)false, (object)"IST")));
  }

  [Test]
  public void TheVerifier_RefusesAWallClockWithAnOperand()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.WallClock, IrType.I64, [L(1)]))), Has.Some.Contains("HostWallClock takes 0 operands, not 1"));

  [Test]
  public void TheVerifier_RefusesAMonotonicClockOfAnotherType()
    => Assert.That(Problems(new IrExprStmt(new IrHost(IrHostOp.MonotonicClock, IrType.F64, []))), Has.Some.Contains("HostMonotonicClock has the type f64, expected i64"));

  [Test]
  public void TheModuleFormat_KeepsEveryOperation() {
    var module = Clock();
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(read.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>().Select(operation => operation.Op),
      Is.EqualTo(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>().Select(operation => operation.Op)));
    Assert.That(Call(read, Host(_berlin), "Local"), Is.EqualTo(Call(module, Host(_berlin), "Local")));
  }

  [Test]
  public void ATreeRebuilt_KeepsTheOperation() {
    var rebuilt = (IrHost)IrTree.With(IrHost.Of(IrHostOp.LocalOffset, L(1)), [L(2)]);
    Assert.That((rebuilt.Op, rebuilt.Type, rebuilt.Arguments.Single()), Is.EqualTo((IrHostOp.LocalOffset, IrType.I64, (IrExpr)L(2))));
  }

  [TestCase(IrHostOp.WallClock, "HostWallClock")]
  [TestCase(IrHostOp.LocalOffset, "HostLocalOffset")]
  [TestCase(IrHostOp.MonotonicClock, "HostMonotonicClock")]
  [TestCase(IrHostOp.Sleep, "HostSleep")]
  [TestCase(IrHostOp.LocalIsDst, "HostLocalIsDst")]
  [TestCase(IrHostOp.LocalAbbreviation, "HostLocalAbbreviation")]
  public void AnOperation_IsNamedAsTheADRNamesIt(IrHostOp op, string name) => Assert.That(IrHostOperations.Name(op), Is.EqualTo(name));

  [TestCase(IrHostOp.Platform, false, false)]
  [TestCase(IrHostOp.Open, true, false)]
  [TestCase(IrHostOp.Remove, true, false)]
  [TestCase(IrHostOp.WallClock, false, true)]
  [TestCase(IrHostOp.Sleep, false, true)]
  [TestCase(IrHostOp.LocalIsDst, false, true)]
  [TestCase(IrHostOp.LocalAbbreviation, false, true)]
  public void AnOperation_IsOfTheFilesOrOfTheClock(IrHostOp op, bool file, bool clock)
    => Assert.That((IrHostOperations.IsFile(op), IrHostOperations.IsClock(op)), Is.EqualTo((file, clock)));

  [TestCase(IrHostOp.LocalOffset, false)]
  [TestCase(IrHostOp.Sleep, false)]
  [TestCase(IrHostOp.LocalIsDst, true)]
  [TestCase(IrHostOp.LocalAbbreviation, true)]
  public void AnOperation_ReadsTheTypeRecordOrNot(IrHostOp op, bool record) => Assert.That(IrHostOperations.IsZoneRecord(op), Is.EqualTo(record));

  [Test]
  public void TheTypeRecord_IsReadAtAnInstant()
    => Assert.That(new[] { IrHostOp.LocalIsDst, IrHostOp.LocalAbbreviation }.Select(op => (IrHostOperations.TypeOf(op), IrHostOperations.OperandsOf(op).Single())),
      Is.EqualTo(new[] { (IrType.Bool, IrType.I64), (IrType.String, IrType.I64) }));

  private static readonly string[] _clock = ["HostWallClock", "HostLocalOffset", "HostMonotonicClock", "HostSleep"];

  [Test]
  public void CSharp_WritesTheClockOfDotNet() {
    var text = CSharpEmitter.Emit(Clock(), CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("DateTime.UtcNow.Ticks").And.Contain("ToLocalTime()").And.Contain("Stopwatch.GetTimestamp()").And.Contain("Thread.Sleep"));
  }

  [Test]
  public void CSharp_ReadsTheTypeRecordOfTheZoneFile() {
    var text = CSharpEmitter.Emit(Zone(), CSharpProfile.Net100).Single().Content;
    Assert.That(text, Does.Contain("HostClock.IsDst(").And.Contain("HostClock.Abbreviation(").And.Contain("/usr/share/zoneinfo").And.Contain("TimeZoneInfo.Local"));
  }

  [Test]
  public void CSharp_BeforeTimeZoneInfo_ReadsTheZoneOfTheFramework() {
    var text = CSharpEmitter.Emit(Zone(), CSharpProfile.Net20).Single().Content;
    Assert.That((text.Contains("TimeZone.CurrentTimeZone"), text.Contains("TimeZoneInfo")), Is.EqualTo((true, false)));
  }

  [Test]
  public void CSharp_WithoutTheRow_RefusesEachOperationOnce() {
    var table = new CSharpCapabilities(CSharpCapabilities.Default.Rows.Where(row => row.Name != CSharpHostRows.Clock));
    Assert.That(CSharpEmitter.Check(Clock(), CSharpProfile.Net100, table).Select(problem => problem.Message),
      Is.EquivalentTo(_clock.Select(name => $"host operation '{name}' cannot be expressed in profile 'net10.0': it has no clock")));
  }

  [Test]
  public void CSharp_EveryProfileHasTheClock() {
    foreach (var profile in CSharpProfile.All)
      Assert.That(CSharpCapabilities.Default.HasApi(CSharpHostRows.Clock, profile), Is.True, profile.Name);
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All;

  /// <summary>The clock through <c>HostClock</c> is what the compiler of each profile accepts.</summary>
  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheClockItsCompilerAccepts(CSharpProfile profile) {
    var text = CSharpEmitter.Emit(Clock(), profile).Single().Content;
    Assert.That(Polypiler.Prototype.Testing.GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>The zone file's reader of <c>HostClock</c> is what the compiler of each profile accepts.</summary>
  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_EveryProfile_WritesTheTypeRecordItsCompilerAccepts(CSharpProfile profile) {
    var text = CSharpEmitter.Emit(Zone(), profile).Single().Content;
    Assert.That(Polypiler.Prototype.Testing.GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  [Test]
  public void JavaScript_RefusesTheTypeRecordOnce()
    => Assert.That(LegalizedJavaScript.Check(Zone(), JavaScriptProfile.Parse("es2022", "esm", null)).Select(problem => problem.Message),
      Is.EquivalentTo(new[] { "HostLocalIsDst", "HostLocalAbbreviation" }.Select(name => $"host operation '{name}' cannot be expressed in profile 'es2022': it has no zone record")));

  [TestCase("es2022", "esm", null, true, true)]
  [TestCase("es2017", "cjs", null, false, true)]
  [TestCase("es2015", "cjs", null, false, false)]
  [TestCase("es5", "cjs", null, false, false)]
  [TestCase("es2022", "iife", null, true, true)]
  [TestCase("es2022", "esm", JavaScriptHost.Browser, true, true)]
  public void JavaScript_WritesTheClockInEveryHost(string level, string module, JavaScriptHost? host, bool big, bool atomics) {
    var profile = JavaScriptProfile.Parse(level, module, module == "iife" ? "Lib" : null);
    if (host is { } given)
      profile = profile with { Host = given };

    Assert.That(LegalizedJavaScript.Check(Clock(), profile), Is.Empty);
    var text = LegalizedJavaScript.Emit(Clock(), profile).Single().Content;
    Assert.That((text.Contains("1000000n"), text.Contains("Atomics.wait"), text.Contains("Date.now()"), text.Contains("getTimezoneOffset()")), Is.EqualTo((big, atomics, true, true)), text);
  }

  [Test]
  public void Python_HasNoClockYet() => Assert.That(PythonEmitter.Check(Clock(), PythonProfile.Default), Is.Not.Empty);

  [Test]
  public void Rust_HasNoClockYet() => Assert.That(RustEmitter.Check(Clock(), RustProfile.Default), Is.Not.Empty);

}
