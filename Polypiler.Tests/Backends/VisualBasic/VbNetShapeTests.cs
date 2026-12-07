using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The records of shapes in Visual Basic .NET (#1604, step 3): a shape is a class of public fields,
/// so that a record written through one variable is read through another as the map of its source is.
/// The cases of <see cref="ShapeCases"/>, compiled by Roslyn and called against the interpreter.
/// </summary>
[TestFixture]
public sealed class VbNetShapeTests {

  private static string Emitted(IrModule module, VisualBasicProfile? profile = null) {
    var problems = VisualBasicEmitter.Check(module, profile ?? VisualBasicProfile.VbNetLatest);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return VisualBasicEmitter.Emit(module, profile ?? VisualBasicProfile.VbNetLatest).Single(file => file.Path.EndsWith(".vb", System.StringComparison.Ordinal)).Content;
  }

  [Test]
  public void AShape_IsAClassOfItsFields() {
    var text = Emitted(ShapeCases.Module());
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("Public NotInheritable Class FPShape").And.Contain("End Class"));
      Assert.That(text, Does.Contain("Public x As Integer = 0").And.Contain("Public y As Integer = 0"));
      Assert.That(text, Does.Contain("New FPShape()"));
      Assert.That(text, Does.Not.Contain("ctor"), "the constructor that sets nothing is the class's own New");
    });
  }

  /// <summary>Test design 5: a record written through an alias is read through the original, as the IR shares it.</summary>
  [Test, Category("Slow")]
  public void TheShapes_ComputeWhatTheInterpreterComputes() {
    var source = Emitted(ShapeCases.Module());
    var assembly = VbNetFixtures.Load(source);
    foreach (var (function, argument) in ShapeCases.Calls()) {
      var call = new PrototypeCall(function, [argument]);
      Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(ShapeCases.Source(), call)), $"{function}({argument})\n{source}");
    }
  }

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.NetAll)), Category("Slow")]
  public void TheShapes_CompileForEveryProfile(VisualBasicProfile profile)
    => Assert.That(VbNetFixtures.Complaints(Emitted(ShapeCases.Module(), profile), profile), Is.Empty);

  /// <summary>A constructor that does more than make the record has no place in a class of fields, and is refused by the shape.</summary>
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
    var problems = VisualBasicEmitter.Check(changed, VisualBasicProfile.VbNetLatest).Select(problem => problem.Message);
    Assert.That(problems, Has.Some.Contains($"the constructor of the shape '{shape.Name}' does more than make its record"));
  }

  /// <summary>A class that is no shape stays refused.</summary>
  [Test]
  public void AClassThatIsNoShape_IsRefused() {
    var module = UnionCases.Module() with { Functions = [UnionCases.BoxConstructor()], Types = [UnionCases.Box] };
    var problems = VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.Message);
    Assert.That(problems, Has.Some.Contains("the type 'Box' (ClassType) has no Visual Basic representation"));
  }

}
