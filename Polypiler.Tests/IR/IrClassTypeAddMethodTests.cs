using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// A method added to a class whose members are defined (#2565): a frontend that makes a method only where it is first
/// called - the specialization of a generic method - adds it after the others, once, and never before they are defined.
/// </summary>
[TestFixture]
public sealed class IrClassTypeAddMethodTests {

  [Test]
  public void AMethod_JoinsTheDefinedOnes_AfterThem() {
    var type = new IrClassType("C");
    var first = new IrMethod("f", "C.f", false);
    type.DefineMembers([], [first], [], []);
    var late = new IrMethod("id", "C.id_i32", true);
    type.AddMethod(late);
    Assert.That(type.Methods, Is.EqualTo(new[] { first, late }));
    Assert.That(type.Functions, Does.Contain("C.id_i32"));
  }

  [Test]
  public void AMethod_BeforeTheMembersAreDefined_IsRefused()
    => Assert.That(() => new IrClassType("Early").AddMethod(new IrMethod("id", "Early.id_i32", true)),
      Throws.InvalidOperationException.With.Message.Contains("'Early' are not defined yet"));

  [Test]
  public void AMethodTheClassHasAlready_IsRefused() {
    var type = new IrClassType("Twice");
    var method = new IrMethod("id", "Twice.id_i32", true);
    type.DefineMembers([], [method], [], []);
    Assert.That(() => type.AddMethod(method), Throws.InvalidOperationException.With.Message.Contains("'Twice' has the method 'Twice.id_i32' already"));
    Assert.That(type.Methods.Count(), Is.EqualTo(1));
  }

}
