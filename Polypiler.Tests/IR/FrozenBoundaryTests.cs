using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The frozen boundary of a module (#3753): the fields, globals, constants and results that let a frozen Array out, and the writes made
/// on the promise that a target types them read-only - in the module format, under the verifier, and as a backend reports them.
/// </summary>
[TestFixture]
public sealed class FrozenBoundaryTests {

  private static readonly IrType Words = IrType.Array(IrType.U32);

  private static readonly Diagnostic Write = new("PLY1102", DiagnosticSeverity.Error, "'a store into an element of an Array that may be frozen' is not supported yet", "m.js", 3, 7) {
    ExitCode = Core.ExitCode.UnsupportedConstruct, Rule = "frontend.javascript"
  };

  /// <summary>A module with a struct of an Array field and a number field, an Array global, an Array constant and an Array result.</summary>
  private static (IrModule Module, IrStructType Type, IrGlobal Global, IrModuleConst Table) Module(System.Func<IrStructType, IrGlobal, IrModuleConst, IrFrozenBoundary> boundary) {
    var type = new IrStructType("Rows", [new IrField("Table", Words, true), new IrField("Count", IrType.I32, true)]);
    var table = new IrModuleConst("Sbox", Words, [1, 2, 3]);
    var global = new IrGlobal("Box", Words, new IrNewArray(Words, new IrConst(IrType.I32, 2)));
    var get = new IrFunction("Get", true, Words, [], [], new IrBlock([new IrReturn(new IrNewArray(Words, new IrConst(IrType.I32, 2)))]));
    var count = new IrFunction("Count", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))]));
    var module = new IrModule("Frozen", [get, count], [table]) { Types = [type], Globals = [global] };
    return (module with { FrozenBoundary = boundary(type, global, table) }, type, global, table);
  }

  private static IrFrozenBoundary Everything(IrStructType type, IrGlobal global, IrModuleConst table)
    => new([type.Fields[0]], [global], [table], ["Get"], [Write]);

  /// <summary>Happy path: every kind of mark and the write survive the module format, and the module stays well-typed.</summary>
  [Test]
  public void TheMarksAndTheWrites_RoundTripThroughTheModuleFormat() {
    var (module, _, _, _) = Module(Everything);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var bytes = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(bytes);
    var boundary = read.FrozenBoundary;
    Assert.That(boundary.Fields.Select(field => field.Name), Is.EqualTo(new[] { "Table" }));
    Assert.That(boundary.Marks(read.Types[0].Fields[0]), Is.True);
    Assert.That(boundary.Marks(read.Types[0].Fields[1]), Is.False);
    Assert.That(boundary.Marks(read.Globals[0]), Is.True);
    Assert.That(boundary.Marks(read.Constants[0]), Is.True);
    Assert.That(boundary.Marks(read.Functions[0]), Is.True);
    Assert.That(boundary.Marks(read.Functions[1]), Is.False);
    Assert.That(boundary.Writes, Is.EqualTo(new[] { Write }));
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(bytes));
  }

  /// <summary>Boundary: a module that marks nothing writes the bytes it always wrote, and reads back with no boundary.</summary>
  [Test]
  public void AModuleThatMarksNothing_WritesNoTable() {
    var (module, _, _, _) = Module((_, _, _) => IrFrozenBoundary.None);
    var bytes = IrModuleFormat.Write(module);
    Assert.That(bytes, Is.EqualTo(IrModuleFormat.Write(module with { FrozenBoundary = IrFrozenBoundary.None })));
    Assert.That(IrModuleFormat.Read(bytes).FrozenBoundary.IsEmpty, Is.True);
  }

  /// <summary>Equivalence: a write without a file, a position or an exit code, and one mark alone, each round-trip.</summary>
  [Test]
  public void AWriteWithoutAPlaceAndAMarkAlone_RoundTrip() {
    var bare = new Diagnostic("PLY1102", DiagnosticSeverity.Error, "bare");
    var (module, _, _, _) = Module((_, global, _) => new IrFrozenBoundary([], [global], [], [], [bare]));
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module)).FrozenBoundary;
    Assert.That(read.Writes, Is.EqualTo(new[] { bare }));
    Assert.That(read.Globals, Has.Count.EqualTo(1));
    Assert.That(read.IsEmpty, Is.False);
  }

  /// <summary>Exception paths: a mark on what holds no Array, or on what is not the module's, is a verifier error naming it.</summary>
  [TestCase("number field", "Count", "holds no Array")]
  [TestCase("foreign field", "Elsewhere", "a field of no type of the module")]
  [TestCase("foreign global", "Other", "a global that is not the module's")]
  [TestCase("number global", "Flag", "holds no Array")]
  [TestCase("foreign constant", "Far", "a constant that is not the module's")]
  [TestCase("number constant", "One", "holds no Array")]
  [TestCase("missing result", "Gone", "a function the module does not declare")]
  [TestCase("number result", "Count", "which is no Array")]
  public void AMarkOnWhatHoldsNoArrayOrIsNotTheModules_IsAVerifierError(string kind, string name, string words) {
    var flag = new IrGlobal("Flag", IrType.I32, null);
    var one = new IrModuleConst("One", IrType.U32, [1]);
    var (module, _, _, _) = Module((type, _, _) => kind switch {
      "number field" => new([type.Fields[1]], [], [], [], []),
      "foreign field" => new([new IrField("Elsewhere", Words, true)], [], [], [], []),
      "foreign global" => new([], [new IrGlobal("Other", Words, null)], [], [], []),
      "number global" => new([], [flag], [], [], []),
      "foreign constant" => new([], [], [new IrModuleConst("Far", Words, [1])], [], []),
      "number constant" => new([], [], [one], [], []),
      "missing result" => new([], [], [], ["Gone"], []),
      _ => new([], [], [], ["Count"], [])
    });
    if (kind == "number global")
      module = module with { Globals = [.. module.Globals, flag] };

    if (kind == "number constant")
      module = module with { Constants = [.. module.Constants, one] };

    var messages = IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message).ToList();
    Assert.That(messages, Has.Some.Contains(name).And.Contains(words), string.Join("; ", messages));
  }

  /// <summary>Equivalence: an optional Array and a list are Arrays a mark may name; a number and an optional number are not.</summary>
  [Test]
  public void TheTypesAMarkMayName_AreArraysListsAndTheirOptionals() {
    Assert.That(IrFrozenBoundary.Holds(Words), Is.True);
    Assert.That(IrFrozenBoundary.Holds(IrType.List(IrType.U32)), Is.True);
    Assert.That(IrFrozenBoundary.Holds(IrType.Optional(Words)), Is.True);
    Assert.That(IrFrozenBoundary.Holds(IrType.I32), Is.False);
    Assert.That(IrFrozenBoundary.Holds(IrType.Optional(IrType.I32)), Is.False);
  }

  /// <summary>
  /// Happy path and its counterpart: a backend that types the boundary read-only reports none of the writes, any other reports each.
  /// </summary>
  [Test]
  public void ABackendThatTypesNoBoundary_ReportsTheWrites() {
    var (module, _, _, _) = Module(Everything);
    Assert.That(IrFrozenBoundary.Warnings(module, honoured: true), Is.Empty);
    Assert.That(IrFrozenBoundary.Warnings(module, honoured: false), Is.EqualTo(new[] { Write }));
  }

  /// <summary>The note names each mark and each write, and a module without any gives none.</summary>
  [Test]
  public void TheNote_NamesEachMarkAndEachWrite() {
    var (module, _, _, _) = Module(Everything);
    Assert.That(IrFrozenBoundary.Describe(module), Is.EqualTo(
      "read-only at the boundary: field Rows.Table, global Box, constant Sbox, result of Get; writes safe only so: "
      + "'a store into an element of an Array that may be frozen' is not supported yet at m.js(3,7)"));
    Assert.That(IrFrozenBoundary.Describe(Module((_, _, _) => IrFrozenBoundary.None).Module), Is.Empty);
    var foreign = Module((_, _, _) => new IrFrozenBoundary([new IrField("Elsewhere", Words, true)], [], [], [], [])).Module;
    Assert.That(IrFrozenBoundary.Describe(foreign), Is.EqualTo("read-only at the boundary: field ?.Elsewhere; writes safe only so: "));
  }

}
