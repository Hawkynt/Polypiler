using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Objects;

/// <summary>
/// The one instance of a class is made on the first read of its global (<see cref="IrInstances"/>, #3967): the interpreter
/// does so, and so does the module <see cref="IrInstances.ByFunctions"/> writes for the targets that would make it when the module is loaded.
/// </summary>
[TestFixture]
public sealed class IrInstancesTests {

  /// <summary>A class with one instance whose constructor runs the statements.</summary>
  private sealed class Single {

    public IrClassType Type { get; }

    public IrGlobal Global { get; }

    public IrFunction Constructor { get; }

    public Single(string name, IReadOnlyList<IrField> fields, Func<IrLocal, IReadOnlyList<IrStmt>> body) {
      this.Type = new IrClassType(name) { IsSealed = true };
      this.Type.Inherit(null, []);
      this.Type.Define(fields);
      var constructor = new IrConstructor(name + ".ctor");
      this.Type.DefineMembers([constructor], [], [], []);
      this.Global = new IrGlobal(name + "_INSTANCE", IrType.Object(this.Type), null);
      this.Type.DefineInstance(this.Global);
      var self = new IrLocal("this", IrType.Object(this.Type));
      this.Constructor = new IrFunction(name + ".ctor", false, IrType.Void, [self], [], new IrBlock(body(self)));
    }

    public IrStmt Creation => new IrGlobalAssign(this.Global, new IrNew(IrType.Object(this.Type), this.Type.Constructors[0], []));

    public IrExpr Read => new IrGlobalRef(this.Global);

    /// <summary>A statement that reads the instance: whether it is null, printed.</summary>
    public IrStmt Use => Ask(new IrIsNull(this.Read));

  }

  /// <summary>A statement that prints whether a condition holds.</summary>
  private static IrIf Ask(IrExpr condition) => new(condition, new IrBlock([Print("True")]), new IrBlock([Print("False")]));

  private static IrWriteLine Print(string text) => new(new IrStrConst(text));

  private static IrModule Module(IReadOnlyList<Single> singles, IReadOnlyList<IrStmt> main, params IrStmt[] rest) => new("M", [
    .. singles.Select(single => single.Constructor),
    new IrFunction("init", false, IrType.Void, [], [], new IrBlock([.. singles.Select(single => single.Creation), .. rest])),
    new IrFunction("f", true, IrType.Void, [], [], new IrBlock(main))
  ]) { Types = [.. singles.Select(single => single.Type)], Globals = [.. singles.Select(single => single.Global)], Initializer = "init" };

  private static string Run(IrModule module, int calls = 1) {
    var lines = new List<string>();
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    try {
      var instance = IrInterpreter.Instantiate(module, lines.Add);
      for (var call = 0; call < calls; ++call)
        try {
          instance.Call("f");
        } catch (IrTrapException trap) {
          lines.Add(trap.Trap.ToString());
        }
    } catch (IrTrapException trap) {
      lines.Add("loading: " + trap.Trap);
    }

    return string.Join(" ", lines);
  }

  private static Single Speaking(string name = "O", params IrStmt[] after) => new(name, [], _ => [Print(name), .. after]);

  [Test]
  public void AnInstance_IsMadeOnItsFirstRead_Once() {
    var single = Speaking();
    var module = Module([single], [Print("main"), single.Use, single.Use]);
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("main O False False"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("main O False False"));
      Assert.That(Run(module, 2), Is.EqualTo("main O False False main False False"));
    });
  }

  [Test]
  public void AnInstanceNothingReads_IsNeverMade() {
    var module = Module([Speaking()], [Print("main")]);
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("main"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("main"));
    });
  }

  [Test]
  public void AnInstanceReadByTheConstructorOfAnother_IsMadeInIt() {
    var inner = Speaking("I");
    var outer = Speaking("O", inner.Use, Print("made"));
    var module = Module([outer, inner], [Print("main"), outer.Use, inner.Use]);
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("main O I False made False False"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("main O I False made False False"));
    });
  }

  [Test]
  public void AConstructorThatReadsItsOwnInstance_FindsNone() {
    var self = new Single("S", [], _ => [Print("S")]);
    var constructor = self.Constructor with { Body = new IrBlock([Print("S"), self.Use]) };
    var module = Module([self], [self.Use]);
    module = module with { Functions = [.. module.Functions.Select(function => function.Name == "S.ctor" ? constructor : function)] };
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("S True False"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("S True False"));
    });
  }

  // The first use reports what the constructor throws; the interpreter reports it to every later one, as .NET does.
  [Test]
  public void AConstructorThatThrows_ThrowsWhereTheInstanceIsFirstUsed() {
    var zero = new IrGlobal("zero", IrType.I32, null);
    var single = Speaking("O", new IrGlobalAssign(zero, new IrBinary(IrBinaryOp.Divide, new IrConst(IrType.I32, 1), new IrGlobalRef(zero))));
    var module = Module([single], [Print("main"), single.Use]);
    module = module with { Globals = [.. module.Globals, zero] };
    Assert.Multiple(() => {
      Assert.That(Run(module, 2), Is.EqualTo("main O DivideByZero main DivideByZero"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("main O DivideByZero"));
    });
  }

  // What else the initializer does stays when the module is loaded.
  [Test]
  public void TheRestOfTheInitializer_RunsWhenTheModuleIsLoaded() {
    var single = Speaking();
    var module = Module([single], [Print("main"), single.Use], Print("load"));
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("load main O False"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("load main O False"));
    });
  }

  // A constructor that only gives fields values nobody can tell the time of: the module stays as it is.
  [Test]
  public void AQuietConstructor_IsLeftToTheInitializer() {
    var field = new IrField("n", IrType.I32, false);
    var quiet = new Single("Q", [field], self => [new IrFieldStore(new IrLocalRef(self), field, new IrConst(IrType.I32, 7)), new IrReturn(null)]);
    var loud = Speaking("L");
    var alone = Module([quiet], [quiet.Use]);
    var both = IrInstances.ByFunctions(Module([loud, quiet], [Print("main"), quiet.Use, loud.Use]));
    Assert.Multiple(() => {
      Assert.That(IrInstances.ByFunctions(alone), Is.SameAs(alone));
      Assert.That(Run(alone), Is.EqualTo("False"));
      Assert.That(Run(both), Is.EqualTo("main False L False"));
      Assert.That(both.Functions.Select(function => function.Name), Does.Contain("L_INSTANCE_get").And.Not.Contain("Q_INSTANCE_get"));
      Assert.That(both.Functions.Single(function => function.Name == "init").Body.Statements, Has.Count.EqualTo(1));
    });
  }

  [Test]
  public void AFieldThatReadsTheState_IsNoQuietConstructor() {
    var (field, state) = (new IrField("n", IrType.I32, false), new IrGlobal("state", IrType.I32, new IrConst(IrType.I32, 1)));
    var single = new Single("O", [field], self => [new IrFieldStore(new IrLocalRef(self), field, new IrGlobalRef(state))]);
    var module = Module([single], [new IrGlobalAssign(state, new IrConst(IrType.I32, 5)), Ask(new IrBinary(IrBinaryOp.Equal, new IrFieldLoad(single.Read, field), new IrConst(IrType.I32, 5)))]);
    module = module with { Globals = [.. module.Globals, state] };
    Assert.Multiple(() => {
      Assert.That(Run(module), Is.EqualTo("True"));
      Assert.That(Run(IrInstances.ByFunctions(module)), Is.EqualTo("True"));
    });
  }

  [Test]
  public void NamesOfTheModule_AreNotTakenTwice() {
    var single = Speaking();
    var module = Module([single], [single.Use]);
    module = module with { Functions = [.. module.Functions, new IrFunction("O_INSTANCE_get", true, IrType.Void, [], [], new IrBlock([]))] };
    var written = IrInstances.ByFunctions(module);
    Assert.Multiple(() => {
      Assert.That(written.Functions.Select(function => function.Name), Is.Unique.And.Contains("O_INSTANCE_get_"));
      Assert.That(Run(written), Is.EqualTo("O False"));
    });
  }

  [Test]
  public void AWrittenModule_StaysOne_AndKeepsItsMark() {
    var single = Speaking();
    var written = IrInstances.ByFunctions(Module([single], [single.Use]));
    var read = IrModuleFormat.Read(IrModuleFormat.Write(written));
    Assert.Multiple(() => {
      Assert.That(IrInstances.ByFunctions(written), Is.SameAs(written));
      Assert.That(IrInstances.Creations(written), Is.Empty);
      Assert.That(read.InstancesByFunctions, Is.True);
      Assert.That(Run(read), Is.EqualTo("O False"));
    });
  }

  [Test]
  public void AModuleWithoutInstances_IsLeftAlone() {
    var plain = new IrModule("M", [new IrFunction("f", true, IrType.Void, [], [], new IrBlock([]))]);
    Assert.Multiple(() => {
      Assert.That(IrInstances.ByFunctions(plain), Is.SameAs(plain));
      Assert.That(IrInstances.WithoutLeading(plain, 0), Is.SameAs(plain));
      Assert.That(IrInstances.Creations(plain with { Initializer = "nowhere" }), Is.Empty);
    });
  }

}
