using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The clock of the IR (#2067, ADR 0010): the wall clock and the monotonic clock in nanoseconds, the
/// offset of the host's zone at an instant and the sleep, run by the interpreter against a fixed host,
/// checked by the verifier, kept by the module format, and refused by name by the backends until #2068
/// writes them.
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

  private static FixedHost Host(IReadOnlyList<(long From, long Offset)>? zone = null) => new([], new Dictionary<string, string>()) { Zone = zone ?? [] };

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
  public void AnOperation_IsNamedAsTheADRNamesIt(IrHostOp op, string name) => Assert.That(IrHostOperations.Name(op), Is.EqualTo(name));

  [TestCase(IrHostOp.Platform, false, false)]
  [TestCase(IrHostOp.Open, true, false)]
  [TestCase(IrHostOp.Remove, true, false)]
  [TestCase(IrHostOp.WallClock, false, true)]
  [TestCase(IrHostOp.Sleep, false, true)]
  public void AnOperation_IsOfTheFilesOrOfTheClock(IrHostOp op, bool file, bool clock)
    => Assert.That((IrHostOperations.IsFile(op), IrHostOperations.IsClock(op)), Is.EqualTo((file, clock)));

  private static readonly string[] _clock = ["HostWallClock", "HostLocalOffset", "HostMonotonicClock", "HostSleep"];

  [Test]
  public void CSharp_RefusesEachOperationOnceByName()
    => Assert.That(CSharpEmitter.Check(Clock(), CSharpProfile.Net100).Select(problem => problem.Message),
      Is.EquivalentTo(_clock.Select(name => $"host operation '{name}' is not written by the C# backend: the clock (#2068)")));

  [Test]
  public void JavaScript_RefusesEachOperationOnceByName()
    => Assert.That(JavaScriptEmitter.Check(Clock(), JavaScriptProfile.Default).Select(problem => problem.Message),
      Is.EquivalentTo(_clock.Select(name => $"host operation '{name}' is not written by the JavaScript backend: the clock (#2068)")));

  [Test]
  public void Python_HasNoClockYet() => Assert.That(PythonEmitter.Check(Clock(), PythonProfile.Default), Is.Not.Empty);

  [Test]
  public void Rust_HasNoClockYet() => Assert.That(RustEmitter.Check(Clock(), RustProfile.Default), Is.Not.Empty);

}
