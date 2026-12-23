using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Interprocedural;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A class with one instance (<see cref="IrClassType.Instance"/>, #2598): the global the module's
/// initializer makes it into first, which nothing else makes or writes. What the class may be, what the
/// verifier refuses, and that the module format and the sweep of unused globals keep the instance.
/// </summary>
[TestFixture]
public sealed class IrClassInstanceTests {

  /// <summary>The class O with a constructor that takes nothing, its instance O_INSTANCE, and f, which says whether the instance is itself.</summary>
  public sealed class Built {

    public IrClassType O { get; }

    public IrConstructor Constructor { get; } = new("O.ctor");

    public IrGlobal Instance { get; }

    public List<IrStmt> Initializer { get; }

    public List<IrFunction> Others { get; } = [];

    public IrFunction ConstructorBody { get; }

    public Built(bool isAbstract = false, IrLocal? parameter = null, IrExpr? initial = null, IrType? type = null) {
      this.O = new IrClassType("O") { IsAbstract = isAbstract };
      this.O.Inherit(null, []);
      this.O.Define([]);
      this.O.DefineMembers([this.Constructor], [], [], []);
      this.Instance = new IrGlobal("O_INSTANCE", type ?? IrType.Object(this.O), initial);
      var self = new IrLocal("this", IrType.Object(this.O));
      this.ConstructorBody = new IrFunction("O.ctor", false, IrType.Void, parameter is null ? [self] : [self, parameter], [], new IrBlock([]));
      this.Initializer = [new IrGlobalAssign(this.Instance, this.New())];
    }

    public IrNew New() => new(IrType.Object(this.O), this.Constructor, []);

    public IrModule Module(bool define = true, IrGlobal? named = null) {
      if (define)
        this.O.DefineInstance(named ?? this.Instance);

      var read = new IrGlobalRef(this.Instance);
      return new IrModule("M", [
        this.ConstructorBody,
        new IrFunction("init", false, IrType.Void, [], [], new IrBlock([.. this.Initializer])),
        new IrFunction("f", true, IrType.Bool, [], [], new IrBlock([new IrReturn(new IrReferenceEquals(read, read))])),
        .. this.Others
      ]) { Types = [this.O], Globals = [this.Instance], Initializer = "init" };
    }

  }

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void TheInstance_IsVerifiedInterpretedAndKeptByTheFormat() {
    var built = new Built();
    var module = built.Module();
    Assert.Multiple(() => {
      Assert.That(Problems(module), Is.Empty);
      Assert.That(module.Types.OfType<IrClassType>().Single().Instance, Is.SameAs(built.Instance));
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo("true"));
      var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
      Assert.That(IrGraph.Difference(module, read), Is.Null);
      Assert.That(read.Types.OfType<IrClassType>().Single().Instance, Is.SameAs(read.Globals[0]));
    });
  }

  [Test]
  public void AClassWithoutInstance_KeepsNoneThroughTheFormat() {
    var module = new Built().Module(define: false);
    Assert.That(IrModuleFormat.Read(IrModuleFormat.Write(module)).Types.OfType<IrClassType>().Single().Instance, Is.Null);
  }

  [Test]
  public void TheInstance_IsGivenOnceAndAfterTheMembers() {
    var early = new IrClassType("E");
    var global = new IrGlobal("E_INSTANCE", IrType.Object(early), null);
    var built = new Built();
    built.O.DefineInstance(built.Instance);
    Assert.Multiple(() => {
      Assert.That(() => early.DefineInstance(global), Throws.InvalidOperationException.With.Message.Contains("'E'"));
      Assert.That(() => built.O.DefineInstance(built.Instance), Throws.InvalidOperationException.With.Message.Contains("'O'"));
    });
  }

  [Test]
  public void AnUnreadInstance_IsLiveForTheSweepOfGlobals() {
    var built = new Built();
    var module = built.Module() with { Functions = [.. built.Module(define: false).Functions.Where(function => function.Name != "f")] };
    var live = ModuleReachability.Compute(module, null, new ReachabilityOptions { AllGlobalsLive = false }).LiveGlobals;
    Assert.That(live, Does.Contain(built.Instance));
  }

  private static IEnumerable<TestCaseData> Broken() {
    TestCaseData Case(string name, Func<Built, IrModule> make, string message) => new TestCaseData(make, message).SetName("Refused_" + name);
    yield return Case("AGlobalOfAnotherModule", built => built.Module(named: new IrGlobal("X", IrType.Object(built.O), null)), "no global of the module");
    yield return Case("AGlobalWithAnInitializer", built => new Built(initial: new IrNull(IrType.Object(built.O))).Module(), "no global of the module");
    yield return Case("AGlobalOfAnotherType", _ => new Built(type: IrType.Optional(IrType.I32)).Module(), "no global of the module");
    yield return Case("AnAbstractClass", _ => new Built(isAbstract: true).Module(), "is abstract or has no constructor");
    yield return Case("AConstructorThatTakesAValue", _ => new Built(parameter: new IrLocal("x", IrType.I32)).Module(), "is abstract or has no constructor");
    yield return Case("NotMadeByTheInitializer", built => {
      built.Initializer.Clear();
      return built.Module();
    }, "does not make the instance");
    yield return Case("MadeAfterAnotherStatement", built => {
      built.Initializer.Insert(0, new IrExprStmt(new IrConst(IrType.I32, 1)));
      return built.Module();
    }, "does not make the instance");
    yield return Case("MadeTwice", built => {
      built.Initializer.Add(new IrGlobalAssign(built.Instance, built.New()));
      return built.Module();
    }, "does not make the instance");
    yield return Case("MadeElsewhere", built => {
      built.Others.Add(new IrFunction("g", true, IrType.Bool, [], [], new IrBlock([new IrReturn(new IrReferenceEquals(built.New(), built.New()))])));
      return built.Module();
    }, "outside the initializer's first statements");
    yield return Case("WrittenElsewhere", built => {
      built.Others.Add(new IrFunction("g", true, IrType.Void, [], [], new IrBlock([new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrGlobalAssign(built.Instance, new IrNull(IrType.Object(built.O)))]), null)])));
      return built.Module();
    }, "outside the initializer's first statements");
  }

  [TestCaseSource(nameof(Broken))]
  public void AMisusedInstance_IsRefused(Func<Built, IrModule> make, string message)
    => Assert.That(Problems(make(new Built())), Has.Some.Contains(message));

}
