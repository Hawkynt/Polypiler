using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Tests.IR;

/// <summary>
/// ADR 0012 step 2: the resources, the table of what each host operation touches, the verifier's refusal
/// of an operation without a row, and the rules of order - the console streams as one target, the exit
/// as a barrier, an unused read of the platform that goes while the writes around it stay in order.
/// </summary>
[TestFixture]
internal sealed class EffectResourceTests {

  private static IrStrConst S(string text) => new(text);

  private static IrExpr File() => new IrLocalRef(new IrLocal("file", IrHostFiles.TextFileType));

  private static IEnumerable<TestCaseData> Rows() {
    var file = File();
    yield return new TestCaseData(IrHost.Of(IrHostOp.Arguments), "reads, allocates reading Environment").SetName("Host_Arguments");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Environment, S("HOME")), "reads reading Environment").SetName("Host_Environment");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Platform), "reads reading Environment").SetName("Host_Platform");
    yield return new TestCaseData(IrHost.Of(IrHostOp.WriteOutput, S("a")), "writes writing ConsoleOut").SetName("Host_WriteOutput");
    yield return new TestCaseData(IrHost.Of(IrHostOp.WriteError, S("a")), "writes writing ConsoleErr").SetName("Host_WriteError");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Exit, new IrConst(IrType.I32, 1)), "writes, may not end writing Process").SetName("Host_Exit");
    yield return new TestCaseData(IrHost.Open(S("f"), IrFileOpen.Text(IrHostMode.Read)), "reads, allocates, traps reading FileSystem").SetName("Host_OpenForReading");
    yield return new TestCaseData(IrHost.Open(S("f"), IrFileOpen.Text(IrHostMode.Append)), "writes, allocates, traps reading FileSystem writing FileSystem").SetName("Host_OpenForWriting");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Read, file), "writes, traps reading FileSystem writing FileSystem").SetName("Host_Read");
    yield return new TestCaseData(IrHost.Of(IrHostOp.ReadLine, file), "writes, traps reading FileSystem writing FileSystem").SetName("Host_ReadLine");
    yield return new TestCaseData(IrHost.Of(IrHostOp.WriteFile, file, S("x")), "writes, traps writing FileSystem").SetName("Host_WriteFile");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Close, file), "writes, traps writing FileSystem").SetName("Host_Close");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Remove, S("f")), "writes, traps writing FileSystem").SetName("Host_Remove");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Exists, S("f")), "reads reading FileSystem").SetName("Host_Exists");
    var instant = new IrConst(IrType.I64, 0L);
    yield return new TestCaseData(IrHost.Of(IrHostOp.WallClock), "reads reading Clock").SetName("Host_WallClock");
    yield return new TestCaseData(IrHost.Of(IrHostOp.MonotonicClock), "reads reading Clock").SetName("Host_MonotonicClock");
    yield return new TestCaseData(IrHost.Of(IrHostOp.LocalOffset, instant), "reads reading Environment").SetName("Host_LocalOffset");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Sleep, instant), "writes writing Clock").SetName("Host_Sleep");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Input), "reads, allocates reading ConsoleIn").SetName("Host_Input");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Program), "reads reading Environment").SetName("Host_Program");
    yield return new TestCaseData(IrHost.Of(IrHostOp.MakeDirectory, S("d")), "writes, traps writing FileSystem").SetName("Host_MakeDirectory");
    yield return new TestCaseData(IrHost.Of(IrHostOp.RemoveDirectory, S("d")), "writes, traps writing FileSystem").SetName("Host_RemoveDirectory");
    yield return new TestCaseData(IrHost.Of(IrHostOp.List, S("d")), "reads, allocates, traps reading FileSystem").SetName("Host_List");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Size, S("f")), "reads, traps reading FileSystem").SetName("Host_Size");
    yield return new TestCaseData(IrHost.Of(IrHostOp.LocalIsDst, instant), "reads reading Environment").SetName("Host_LocalIsDst");
    yield return new TestCaseData(IrHost.Of(IrHostOp.LocalAbbreviation, instant), "reads reading Environment").SetName("Host_LocalAbbreviation");
    yield return new TestCaseData(IrHost.Of(IrHostOp.Random), "writes reading Random writing Random").SetName("Host_Random");
  }

  /// <summary>Each operation touches what its row says, no more: none is the worst case.</summary>
  [TestCaseSource(nameof(Rows))]
  public void EachHostOperation_TouchesWhatItsRowSays(IrHost operation, string expected)
    => Assert.That(IrHostEffects.Of(operation).ToString(), Is.EqualTo(expected));

  [Test]
  public void EveryHostOperation_HasItsRow()
    => Assert.That(Enum.GetValues<IrHostOp>().Where(op => !IrHostEffects.Declares(op)), Is.Empty);

  /// <summary>An operation without a row is the worst case, and the verifier refuses it.</summary>
  [Test]
  public void AnOperationWithoutARow_IsRefusedByTheVerifier() {
    var unknown = new IrHost((IrHostOp)99, IrType.String, []);
    Assert.That(IrHostEffects.Declares(unknown.Op), Is.False);
    Assert.That(IrHostEffects.Of(unknown).Same(IrEffects.Unknown), Is.True);
    var text = new IrLocal("t", IrType.String);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [text], new IrBlock([new IrDeclare(text, unknown), new IrReturn(null)]))]);
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.ToString()), Has.Some.Contains("declares no effects"));
  }

  /// <summary>A line of a value of the program's own text is a write of standard output; a line of an object may run the program's text conversion.</summary>
  [TestCase(true, "writes writing ConsoleOut")]
  [TestCase(false, "writes, allocates, traps, may not end reading anything writing anything")]
  public void AWrittenLine_WritesStandardOutput(bool text, string expected) {
    var value = text ? (IrExpr)S("a") : new IrNull(IrType.Object(new IrClassType("C")));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([new IrWriteLine(value), new IrReturn(null)]))]);
    Assert.That(IrEffectQuery.Of(module, "F").ToString(), Is.EqualTo(expected));
  }

  private static IrEffects Reading(IrPlace place) => new() { Reads = new HashSet<IrPlace> { place } };

  private static IrEffects Writing(IrPlace place) => new() { Writes = new HashSet<IrPlace> { place } };

  private static IrPlace R(IrResourceKind kind, string? identity = null) => IrResources.Of(kind, identity);

  private static IEnumerable<TestCaseData> Pairs() {
    yield return new TestCaseData(Writing(R(IrResourceKind.ConsoleOut)), Writing(R(IrResourceKind.ConsoleOut)), false).SetName("Order_TwoPrintsStayInOrder");
    yield return new TestCaseData(Writing(R(IrResourceKind.ConsoleOut)), Writing(R(IrResourceKind.ConsoleErr)), false).SetName("Order_OutputAndErrorAreOneTarget");
    yield return new TestCaseData(Writing(R(IrResourceKind.ConsoleOut)), Reading(R(IrResourceKind.ConsoleIn)), false).SetName("Order_APromptStaysBeforeTheRead");
    yield return new TestCaseData(Writing(R(IrResourceKind.ConsoleOut)), Reading(R(IrResourceKind.Environment)), true).SetName("Order_APlatformReadMovesAcrossAPrint");
    yield return new TestCaseData(Writing(R(IrResourceKind.Process)), Reading(R(IrResourceKind.Environment)), false).SetName("Order_TheExitIsABarrier");
    yield return new TestCaseData(Reading(R(IrResourceKind.Clock)), Writing(R(IrResourceKind.Process)), false).SetName("Order_TheExitIsABarrierAfter");
    yield return new TestCaseData(Writing(R(IrResourceKind.Process)), IrEffects.Unknown, false).SetName("Order_TheExitAndTheUnknown");
    yield return new TestCaseData(Writing(R(IrResourceKind.Process)), Writing(new IrPlace(IrPlaceKind.Global, "g")), true).SetName("Order_TheExitAndAGlobal");
    yield return new TestCaseData(Writing(R(IrResourceKind.Memory, "a")), Writing(R(IrResourceKind.Memory, "b")), true).SetName("Order_TwoRegions");
    yield return new TestCaseData(Writing(R(IrResourceKind.Memory, "a")), Reading(R(IrResourceKind.Memory, IrResources.UnknownMemory)), false).SetName("Order_UnknownMemoryOverlapsARegion");
    yield return new TestCaseData(Reading(R(IrResourceKind.Memory, IrResources.UnknownMemory)), Writing(R(IrResourceKind.Memory, "a")), false).SetName("Order_ARegionOverlapsUnknownMemory");
    yield return new TestCaseData(Writing(new IrPlace(IrPlaceKind.Global, "g")), Writing(new IrPlace(IrPlaceKind.Global, "g")), false).SetName("Order_TwoWritesOfAGlobal");
    yield return new TestCaseData(Writing(new IrPlace(IrPlaceKind.Global, "g")), Writing(R(IrResourceKind.ConsoleOut)), true).SetName("Order_AGlobalAndAPrint");
    yield return new TestCaseData(IrEffects.Unknown, Writing(R(IrResourceKind.ConsoleOut)), false).SetName("Order_TheUnknownWritesAll");
    yield return new TestCaseData(Writing(R(IrResourceKind.ConsoleOut)), IrEffects.Unknown, false).SetName("Order_APrintAndTheUnknown");
    yield return new TestCaseData(Reading(R(IrResourceKind.Clock)), Reading(R(IrResourceKind.Clock)), true).SetName("Order_TwoReadsSwap");
    yield return new TestCaseData(IrEffects.None, Writing(R(IrResourceKind.Process)), true).SetName("Order_NothingAndTheExit");
    yield return new TestCaseData(new IrEffects { WritesEverything = true }, Writing(new IrPlace(IrPlaceKind.Global, "g")), false).SetName("Order_AWriteOfAnythingAndAGlobal");
    yield return new TestCaseData(Writing(R(IrResourceKind.Memory, "a")), Reading(R(IrResourceKind.Clock)), true).SetName("Order_MemoryAndTheClock");
  }

  /// <summary>Two pieces swap exactly when ADR 0012's rules let them, in either order.</summary>
  [TestCaseSource(nameof(Pairs))]
  public void TwoPieces_CommuteAsTheRulesSay(IrEffects first, IrEffects second, bool commute) {
    Assert.That(first.Commutes(second), Is.EqualTo(commute));
    Assert.That(second.Commutes(first), Is.EqualTo(commute));
  }

  [TestCase(IrResourceKind.Environment, true)]
  [TestCase(IrResourceKind.Memory, true)]
  [TestCase(IrResourceKind.Clock, false)]
  [TestCase(IrResourceKind.Random, false)]
  [TestCase(IrResourceKind.ConsoleIn, false)]
  [TestCase(IrResourceKind.FileSystem, false)]
  [TestCase(IrResourceKind.Device, false)]
  public void AResource_IsStableAsItsRowSays(IrResourceKind kind, bool stable)
    => Assert.That(IrResources.IsStable(kind), Is.EqualTo(stable));

  [Test]
  public void AResourcePlace_NamesItsKindAndIdentity() {
    Assert.That(R(IrResourceKind.Device, "mmio.0-f").ToString(), Is.EqualTo("Device:mmio.0-f"));
    Assert.That(IrResources.KindOf(R(IrResourceKind.Device, "mmio.0-f")), Is.EqualTo(IrResourceKind.Device));
    Assert.That(IrResources.KindOf(R(IrResourceKind.Clock)), Is.EqualTo(IrResourceKind.Clock));
    Assert.That(() => IrResources.Of(IrResourceKind.Memory), Throws.ArgumentException);
    Assert.That(() => IrResources.Of(IrResourceKind.Clock, "x"), Throws.ArgumentException);
    Assert.That(() => IrResources.KindOf(new IrPlace(IrPlaceKind.Global, "g")), Throws.ArgumentException);
  }

  /// <summary>
  /// The criterion of #1995 with the platform for the clock: an unused read of the platform between two
  /// writes of standard output goes, and the writes stay, in their order.
  /// </summary>
  [Test]
  public void AnUnusedPlatformRead_GoesAndThePrintsStayInOrder() {
    var platform = new IrLocal("p", IrType.String);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [platform], new IrBlock([
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, S("a"))),
      new IrDeclare(platform, IrHost.Of(IrHostOp.Platform)),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, S("b"))),
      new IrReturn(null)]))]);
    var result = new O0005DeadCode().Run(module, _ => true, (_, _) => { });
    Assert.That(IrVerifier.Verify(result), Is.Empty);
    var hosts = IrTree.Nodes(result.Functions[0].Body).OfType<IrHost>().ToList();
    Assert.That(hosts.Select(host => host.Op), Is.EqualTo(new[] { IrHostOp.WriteOutput, IrHostOp.WriteOutput }));
    Assert.That(hosts.Select(host => ((IrStrConst)host.Arguments[0]).Value), Is.EqualTo(new[] { "a", "b" }));
  }

  /// <summary>
  /// The criterion of #1995 with the clock itself: an unused read of the wall clock between two writes of
  /// standard output goes, and the writes stay, in their order.
  /// </summary>
  [Test]
  public void AnUnusedClockRead_GoesAndThePrintsStayInOrder() {
    var now = new IrLocal("now", IrType.I64);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [now], new IrBlock([
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, S("a"))),
      new IrDeclare(now, IrHost.Of(IrHostOp.WallClock)),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, S("b"))),
      new IrReturn(null)]))]);
    var result = new O0005DeadCode().Run(module, _ => true, (_, _) => { });
    Assert.That(IrVerifier.Verify(result), Is.Empty);
    var hosts = IrTree.Nodes(result.Functions[0].Body).OfType<IrHost>().ToList();
    Assert.That(hosts.Select(host => ((IrStrConst)host.Arguments[0]).Value), Is.EqualTo(new[] { "a", "b" }));
  }

  /// <summary>A read of a clock does not cross a sleep, and a sleep is never removed.</summary>
  [Test]
  public void AClockRead_StaysOnItsSideOfASleep() {
    var read = IrHostEffects.Of(IrHost.Of(IrHostOp.MonotonicClock));
    var sleep = IrHostEffects.Of(IrHost.Of(IrHostOp.Sleep, new IrConst(IrType.I64, 1L)));
    Assert.That((read.Commutes(sleep), sleep.Commutes(read)), Is.EqualTo((false, false)));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([
      new IrExprStmt(IrHost.Of(IrHostOp.Sleep, new IrConst(IrType.I64, 1L))),
      new IrReturn(null)]))]);
    var result = new O0005DeadCode().Run(module, _ => true, (_, _) => { });
    Assert.That(IrTree.Nodes(result.Functions[0].Body).OfType<IrHost>().Select(host => host.Op), Is.EqualTo(new[] { IrHostOp.Sleep }));
  }

  /// <summary>An unused read of a file stays: it moves the position of the handle.</summary>
  [Test]
  public void AnUnusedFileRead_Stays() {
    var (file, line) = (new IrLocal("file", IrHostFiles.TextFileType), new IrLocal("line", IrType.String));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [file], [line], new IrBlock([
      new IrDeclare(line, IrHost.Of(IrHostOp.ReadLine, new IrLocalRef(file))),
      new IrReturn(null)]))]);
    var result = new O0005DeadCode().Run(module, _ => true, (_, _) => { });
    Assert.That(IrTree.Nodes(result.Functions[0].Body).OfType<IrHost>().Count(), Is.EqualTo(1));
  }

}
