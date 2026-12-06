using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;
using Polypiler.Tests.Precomputed;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Optional;

/// <summary>
/// The set of missing values of an optional type (#2029, step 1): <c>null</c>, JavaScript's
/// <c>undefined</c> and Visual Basic's <c>Empty</c>. An optional of <c>null</c> alone is the optional
/// every producer makes, written and stored as before; one of more missing values is another type,
/// whose none says which one it is and whose test for none may ask for some of them.
/// </summary>
[TestFixture]
public sealed class IrMissingSetTests {

  private const IrMissing Both = IrMissing.Null | IrMissing.Undefined;

  private static readonly IrType Number = IrType.Optional(IrType.F64, IrMissings.All);

  private static IrModule Module(IrType result, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, result, parameters, locals, new IrBlock(statements))]);

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  [Test]
  public void AnOptionalOfNull_IsTheOptionalOfBefore() {
    Assert.That(IrType.Optional(IrType.F64, IrMissing.Null), Is.EqualTo(IrType.Optional(IrType.F64)));
    Assert.That(IrType.Optional(IrType.F64).Missing, Is.EqualTo(IrMissing.Null));
    Assert.That(IrType.Optional(IrType.F64).ToString(), Is.EqualTo("f64?"));
    Assert.That(IrType.F64.Missing, Is.EqualTo(IrMissing.None));
  }

  [TestCase(Both, "f64?{null|undefined}")]
  [TestCase(IrMissing.Undefined, "f64?{undefined}")]
  [TestCase(IrMissings.All, "f64?{null|undefined|empty}")]
  [TestCase(IrMissing.Empty | IrMissing.Null, "f64?{null|empty}")]
  public void AnotherSet_IsAnotherTypeWrittenWithItsSet(IrMissing missing, string text) {
    var type = IrType.Optional(IrType.F64, missing);
    Assert.That(type.ToString(), Is.EqualTo(text));
    Assert.That(type, Is.Not.EqualTo(IrType.Optional(IrType.F64)));
    Assert.That(type, Is.EqualTo(IrType.Optional(IrType.F64, missing)));
    Assert.That(type.Missing, Is.EqualTo(missing));
  }

  [TestCase(IrMissing.None)]
  [TestCase((IrMissing)8)]
  [TestCase((IrMissing)9)]
  public void AnEmptyOrUnknownSet_IsRefused(IrMissing missing)
    => Assert.That(() => IrType.Optional(IrType.F64, missing), Throws.TypeOf<ArgumentOutOfRangeException>());

  [TestCase(IrMissing.None, IrMissing.Null)]
  [TestCase(IrMissing.Null, IrMissing.Null)]
  [TestCase(IrMissing.Undefined | IrMissing.Empty, IrMissing.Undefined)]
  [TestCase(IrMissing.Empty, IrMissing.Empty)]
  [TestCase(IrMissings.All, IrMissing.Null)]
  public void TheFirstOfASet_IsItsLowestMember(IrMissing set, IrMissing first) => Assert.That(IrMissings.First(set), Is.EqualTo(first));

  [TestCase(IrMissing.None, false)]
  [TestCase(IrMissing.Undefined, true)]
  [TestCase(Both, false)]
  [TestCase(IrMissing.Empty, true)]
  public void ASingleMissingValue_IsOneMember(IrMissing set, bool single) => Assert.That(IrMissings.IsSingle(set), Is.EqualTo(single));

  [TestCase(IrMissing.None, true)]
  [TestCase(IrMissings.All, true)]
  [TestCase((IrMissing)8, false)]
  public void ADefinedSet_HasNoOtherMembers(IrMissing set, bool defined) => Assert.That(IrMissings.IsDefined(set), Is.EqualTo(defined));

  [Test]
  public void TheNodes_DefaultToTheOneMissingValueOfBefore() {
    Assert.That(new IrNone(IrType.Optional(IrType.I32)).Missing, Is.EqualTo(IrMissing.Null));
    Assert.That(new IrNone(IrType.Optional(IrType.I32, IrMissing.Undefined | IrMissing.Empty)).Missing, Is.EqualTo(IrMissing.Undefined));
    Assert.That(new IrNone(IrType.I32).Missing, Is.EqualTo(IrMissing.Null));
    Assert.That(new IrSome(new IrConst(IrType.I32, 1)).Type, Is.EqualTo(IrType.Optional(IrType.I32)));
    Assert.That(new IrSome(new IrConst(IrType.I32, 1), Both).Type, Is.EqualTo(IrType.Optional(IrType.I32, Both)));
    Assert.That(new IrIsNone(new IrNone(Number)).Missing, Is.EqualTo(IrMissing.None));
  }

  /// <summary>The value of a missing value or of a number, and the test for some missing values of it: any (none), or a set.</summary>
  [TestCase(IrMissing.Undefined, IrMissing.None, true)]
  [TestCase(IrMissing.Undefined, IrMissing.Null, false)]
  [TestCase(IrMissing.Undefined, IrMissing.Undefined, true)]
  [TestCase(IrMissing.Null, Both, true)]
  [TestCase(IrMissing.Null, IrMissing.Null, true)]
  [TestCase(IrMissing.Empty, Both, false)]
  [TestCase(IrMissing.Empty, IrMissing.Empty, true)]
  [TestCase(IrMissing.None, IrMissing.None, false)]
  [TestCase(IrMissing.None, IrMissing.Undefined, false)]
  public void ATestForNone_TellsTheMissingValuesApart(IrMissing value, IrMissing tested, bool expected) {
    var x = new IrLocal("x", Number);
    IrExpr held = value == IrMissing.None ? new IrSome(new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.5)), IrMissings.All) : new IrNone(Number) { Missing = value };
    var module = Module(IrType.Bool, [], [x], new IrDeclare(x, held), new IrReturn(new IrIsNone(new IrLocalRef(x)) { Missing = tested }));
    Assert.That(Problems(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(expected));
    var read = IrModuleFormat.Read(IrModuleFormat.Write(module));
    Assert.That(IrGraph.Difference(module, read), Is.Null);
    Assert.That(IrInterpreter.Call(read, "F", []), Is.EqualTo(expected));
  }

  /// <summary>null from the host is the first missing value of the parameter's type; a missing value goes back as null.</summary>
  [Test]
  public void TheBoundary_TakesNullAsTheFirstMissingValue() {
    var p = new IrLocal("p", IrType.Optional(IrType.F64, IrMissing.Undefined | IrMissing.Empty));
    var test = Module(IrType.Bool, [p], [], new IrReturn(new IrIsNone(new IrLocalRef(p)) { Missing = IrMissing.Undefined }));
    Assert.That(IrInterpreter.Call(test, "F", [null!]), Is.True);
    var back = Module(p.Type, [p], [], new IrReturn(new IrNone(p.Type) { Missing = IrMissing.Empty }));
    Assert.That(IrInterpreter.Call(back, "F", [2.5]), Is.Null);
  }

  [Test]
  public void AMissingValueTheTypeDoesNotHold_IsRefused() {
    var x = new IrLocal("x", IrType.Optional(IrType.I32));
    var module = Module(IrType.Bool, [], [x],
      new IrDeclare(x, new IrNone(x.Type) { Missing = IrMissing.Undefined }),
      new IrReturn(new IrIsNone(new IrLocalRef(x)) { Missing = IrMissing.Empty }));
    Assert.That(Problems(module), Is.EqualTo(new[] {
      "ill-typed IR in 'F': the missing value Undefined of the type i32?, which does not hold it",
      "ill-typed IR in 'F': a value of the type i32? is tested for the missing value Empty, which it does not hold"
    }));
  }

  [Test]
  public void NoneOfTwoMissingValuesAtOnce_IsRefused() {
    var x = new IrLocal("x", Number);
    var module = Module(IrType.Void, [], [x], new IrDeclare(x, new IrNone(Number) { Missing = Both }));
    Assert.That(Problems(module), Is.EqualTo(new[] { "ill-typed IR in 'F': the missing value Null, Undefined of the type f64?{null|undefined|empty}, which does not hold it" }));
  }

  [Test]
  public void TwoTestsOfOtherMissingValues_AreNotTheSameShape() {
    var x = new IrLocalRef(new IrLocal("x", Number));
    Assert.That(IrShape.Same(new IrIsNone(x) { Missing = IrMissing.Null }, new IrIsNone(x) { Missing = IrMissing.Undefined }), Is.False);
    Assert.That(IrShape.Same(new IrIsNone(x) { Missing = IrMissing.Null }, new IrIsNone(x) { Missing = IrMissing.Null }), Is.True);
    Assert.That(IrShape.Same(new IrNone(Number) { Missing = IrMissing.Null }, new IrNone(Number) { Missing = IrMissing.Empty }), Is.False);
    Assert.That(IrShape.Same(new IrNone(Number), new IrNone(Number)), Is.True);
  }

  /// <summary>A rebuilt node keeps the missing values it names.</summary>
  [Test]
  public void ARebuiltNode_KeepsItsMissingValues() {
    var x = new IrLocalRef(new IrLocal("x", Number));
    var test = new IrIsNone(x) { Missing = IrMissing.Undefined };
    Assert.That(((IrIsNone)IrTree.With(test, [x])).Missing, Is.EqualTo(IrMissing.Undefined));
    var some = new IrSome(new IrConst(IrType.I32, 1), Both);
    Assert.That(((IrSome)IrTree.With(some, [new IrConst(IrType.I32, 2)])).Type, Is.EqualTo(IrType.Optional(IrType.I32, Both)));
  }

  [TestCase(0)]
  [TestCase(8)]
  public void ASetOfNoMissingValue_IsRefusedByTheFormat(int set) {
    var bytes = IrModuleFormatTests.Expression(writer => {
      writer.Write(IrModuleFormatTests.Const);
      writer.Write((byte)0xFA);
      writer.Write7BitEncodedInt(set);
      writer.Write(IrModuleFormatTests.I32);
      writer.Write(7L);
    });
    Assert.That(() => IrModuleFormat.Read(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains($"{set} is no set of missing values"));
  }

  /// <summary>An optional of null alone writes the bytes it always had: no marker of a set.</summary>
  [Test]
  public void AnOptionalOfNull_WritesNoSet() {
    var x = new IrLocal("x", IrType.Optional(IrType.I32));
    var module = Module(IrType.Bool, [], [x], new IrDeclare(x, new IrNone(x.Type)), new IrReturn(new IrIsNone(new IrLocalRef(x))));
    var other = new IrLocal("x", IrType.Optional(IrType.I32, Both));
    var widened = Module(IrType.Bool, [], [other], new IrDeclare(other, new IrNone(other.Type)), new IrReturn(new IrIsNone(new IrLocalRef(other))));
    Assert.That(IrModuleFormat.Write(widened).Length, Is.GreaterThan(IrModuleFormat.Write(module).Length));
  }

}
