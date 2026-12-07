using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Backends.VisualBasic.Printing;
using Polypiler.Core.Backends.VisualBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The records of shapes in classic Visual Basic (#1604, step 4): a shape is a class module beside the
/// standard module, made by <c>New</c> and assigned by <c>Set</c>, so that two variables share one record
/// as the map of its source is shared. What LibreOffice runs of it is checked in the acceptance tests;
/// here the files, their shape and every refusal.
/// </summary>
[TestFixture]
public sealed class VisualBasicShapeTests {

  private static System.Collections.Generic.IReadOnlyList<Polypiler.Core.GeneratedFile> Emitted(IrModule module, VisualBasicProfile? profile = null) {
    var problems = VisualBasicEmitter.Check(module, profile ?? VisualBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return VisualBasicEmitter.Emit(module, profile ?? VisualBasicProfile.Default);
  }

  [Test]
  public void AShape_IsAClassModuleBesideTheStandardModule() {
    var files = Emitted(ShapeCases.Module());
    Assert.That(files.Select(file => file.Path), Is.EqualTo(new[] { "Shapes.bas", "FPShape.cls", "AliasBShape.cls" }));
    var bas = files[0].Content;
    var cls = files[1].Content;
    Assert.Multiple(() => {
      Assert.That(cls, Does.StartWith("VERSION 1.0 CLASS\nBEGIN\n  MultiUse = -1  'True\nEND\nAttribute VB_Name = \"FPShape\"\n"));
      Assert.That(cls, Does.Contain("Option Explicit\n\nPublic x As Long\nPublic y As Long\n"));
      Assert.That(bas, Does.Contain("Dim p As FPShape").And.Contain("Set p = New FPShape").And.Contain("p.x = 1"));
      Assert.That(bas, Does.Contain("Set a = b"), "a record assigned to another variable is shared");
      Assert.That(bas, Does.Not.Contain("ctor"), "the constructor that sets nothing is New itself");
    });
  }

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.All))]
  public void EveryFile_ParsesBackToItsTree(VisualBasicProfile profile) {
    foreach (var file in Emitted(ShapeCases.Module(), profile)) {
      var read = VbSyntaxReader.ReadModule(file.Content);
      Assert.That(VbPrinter.Print(read), Is.EqualTo(file.Content), file.Path);
      Assert.That(read.IsClass, Is.EqualTo(file.Path.EndsWith(".cls", System.StringComparison.Ordinal)));
    }
  }

  /// <summary>The identity of two records, Nothing and a test for it are <c>Is</c> and <c>Nothing</c>.</summary>
  [Test]
  public void TheIdentityOfRecords_IsIs() {
    var module = ShapeCases.Module();
    var shape = module.Types.OfType<IrClassType>().First(type => type.IsShape);
    var (a, b) = (new IrLocal("a", IrType.Object(shape)), new IrLocal("b", IrType.Object(shape)));
    var made = new IrNew(IrType.Object(shape), shape.Constructors[0], []);
    var same = new IrFunction("Same", true, IrType.Bool, [], [a, b], new IrBlock([
      new IrDeclare(a, made), new IrDeclare(b, new IrNull(IrType.Object(shape))),
      new IrIf(new IrIsNull(new IrLocalRef(b)), new IrBlock([new IrAssign(b, new IrLocalRef(a))]), null),
      new IrReturn(new IrReferenceEquals(new IrLocalRef(a), new IrLocalRef(b)))
    ]));
    var text = Emitted(module with { Functions = [.. module.Functions, same] })[0].Content;
    Assert.That(text, Does.Contain("Set b = Nothing").And.Contain("If b Is Nothing Then").And.Contain("Same = a Is b"));
    Assert.That(VbPrinter.Print(VbSyntaxReader.ReadModule(text)), Is.EqualTo(text), "Is and Nothing read back");
  }

  /// <summary>A constructor that does more than make the record has no place in a class module of variables.</summary>
  [Test]
  public void AShapeWhoseConstructorDoesMore_IsRefused() {
    var module = ShapeCases.Module();
    var shape = module.Types.OfType<IrClassType>().First(type => type.IsShape);
    var self = new IrLocal("this", IrType.Object(shape));
    var constructor = shape.Constructors[0].Function;
    var changed = module with {
      Functions = [.. module.Functions.Select(function => function.Name == constructor
        ? function with { Body = new IrBlock([new IrFieldStore(new IrLocalRef(self), shape.Fields[0], new IrConst(IrType.I32, 1))]) }
        : function)]
    };
    Assert.That(VisualBasicEmitter.Check(changed, VisualBasicProfile.Default).Select(problem => problem.Message), Has.Some.Contains($"the constructor of the shape '{shape.Name}' does more than make its record"));
  }

  /// <summary>A field of an array, a struct or an object, which a variable of a class module would not hold as the IR does, is refused by name.</summary>
  [Test]
  public void AFieldThatIsNoValue_IsRefused() {
    var shape = new IrClassType("S") { IsShape = true };
    var constructor = new IrConstructor("S..ctor");
    shape.Inherit(null, []);
    shape.Define([new IrField("items", IrType.Array(IrType.I32), false), new IrField("point", IrType.Struct(UnionCases.Point), false), new IrField("next", IrType.Object(shape), false)]);
    shape.DefineMembers([constructor], [], [], []);
    var module = new IrModule("M", [new IrFunction("S..ctor", false, IrType.Void, [new IrLocal("this", IrType.Object(shape))], [], new IrBlock([]))]) { Types = [UnionCases.Point, shape] };
    var problems = VisualBasicEmitter.Check(module, VisualBasicProfile.Default).Select(problem => problem.Message).ToList();
    foreach (var field in new[] { "items", "point", "next" })
      Assert.That(problems, Has.Some.Contains($"the field '{field}' of the shape 'S'"), field);
  }

  /// <summary>A class that is no shape stays refused.</summary>
  [Test]
  public void AClassThatIsNoShape_IsRefused() {
    var module = UnionCases.Module() with { Functions = [UnionCases.BoxConstructor()], Types = [UnionCases.Box] };
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.Default).Select(problem => problem.Message), Has.Some.Contains("the type 'Box' (ClassType) has no Visual Basic representation"));
  }

}
