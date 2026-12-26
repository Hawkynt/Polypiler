using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;

using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The closed tagged unions in Visual Basic .NET (#1604, step 1): a union is an <c>Object</c> under
/// <c>Option Strict On</c>, its tag a helper of <c>TypeOf … Is</c>, an untested payload a helper that
/// throws an <c>InvalidCastException</c> for another member. The cases of <see cref="UnionCases"/>
/// whose members Visual Basic .NET writes, compiled by Roslyn and called against the interpreter.
/// </summary>
[TestFixture]
public sealed class VbNetUnionTests {

  private static readonly string[] _functions = UnionCases.ScalarFunctions;

  private static IrModule Module() => UnionCases.ScalarModule();

  private static string Emitted(IrModule module, VisualBasicProfile? profile = null)
    => VisualBasicEmitter.Emit(module, profile ?? VisualBasicProfile.VbNetLatest).Single(file => file.Path.EndsWith(".vb", System.StringComparison.Ordinal)).Content;

  [Test]
  public void AUnion_IsAnObjectReadByItsHelpers() {
    var text = Emitted(Module());
    Assert.That(text, Does.Contain("Option Strict On"));
    Assert.That(text, Does.Contain("As Object").And.Contain("Return CObj(\"a\")").And.Contain("Return CObj(7)"));
    Assert.That(text, Does.Contain("Private Function PlyUnionTag1(ByVal o As Object) As Integer").And.Contain("If TypeOf o Is Integer Then"));
    Assert.That(text, Does.Contain("Throw New System.InvalidCastException()"), "an untested payload of another member");
    Assert.That(text, Does.Contain("DirectCast(u, String)"), "a tested payload is cast without the check");
    Assert.That(text, Does.Contain("PlyUnionEquals1("), "two values compared");
  }

  [Test, Category("Slow")]
  public void TheCases_ComputeWhatTheInterpreterComputes() {
    var module = Module();
    var source = Emitted(module);
    var assembly = VbNetFixtures.Load(source);
    foreach (var (function, arguments) in UnionCases.Calls().Where(call => _functions.Contains(call.Function))) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)),
        $"{function}({string.Join(", ", arguments)})\n{source}");
    }
  }

  /// <summary>The union of a BigInt and a Number, and lists and arrays of it, which Visual Basic .NET writes since it has a BigInteger (#3015).</summary>
  [Test, Category("Slow")]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes() {
    var module = BigNumberUnionCases.Module();
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest), Is.Empty);
    var source = Emitted(module);
    var assembly = VbNetFixtures.Load(source);
    foreach (var (function, arguments) in BigNumberUnionCases.Calls()) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)),
        $"{function}({string.Join(", ", arguments)})\n{source}");
    }
  }

  /// <summary>A new array of a union of an integer, a double or a truth value first holds that member's zero in every element (#3015).</summary>
  [Test, Category("Slow")]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes() {
    var module = FreshUnionCases.Module();
    var source = Emitted(module);
    var assembly = VbNetFixtures.Load(source);
    foreach (var (function, arguments) in FreshUnionCases.Calls()) {
      var call = new PrototypeCall(function, [.. arguments.Cast<object>()]);
      Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)),
        $"{function}({string.Join(", ", arguments)})\n{source}");
    }
  }

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.NetAll)), Category("Slow")]
  public void TheCases_CompileForEveryProfile(VisualBasicProfile profile)
    => Assert.That(VbNetFixtures.Complaints(Emitted(Module(), profile), profile), Is.Empty);

  /// <summary>A function that returns, by its argument, each value in turn as a member of the union, and the last one otherwise.</summary>
  private static IrFunction Maker(string name, IrType union, params (int Member, IrExpr Value)[] members) {
    var which = new IrLocal("which", IrType.I32);
    var body = members.SkipLast(1).Select((member, index) => (IrStmt)new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), new IrConst(IrType.I32, index)),
      new IrBlock([new IrReturn(new IrUnionOf(union, member.Member, member.Value))]), null)).Append(new IrReturn(new IrUnionOf(union, members[^1].Member, members[^1].Value)));
    return new IrFunction(name, false, union, [which], [], new IrBlock([.. body]));
  }

  /// <summary>A union of a structure and a string, and one of an optional string and a number, which may hold Nothing.</summary>
  private static IrModule Kinds() {
    var pointOrText = IrType.Union(IrType.Struct(UnionCases.Point), IrType.String);
    var maybe = IrType.Union(IrType.Optional(IrType.String), IrType.I32);
    int Index(IrType union, IrType member) => union.UnionType!.Members.ToList().IndexOf(member);
    var (point, text) = (Index(pointOrText, IrType.Struct(UnionCases.Point)), Index(pointOrText, IrType.String));
    var (optional, number) = (Index(maybe, IrType.Optional(IrType.String)), Index(maybe, IrType.I32));
    var which = new IrLocal("which", IrType.I32);
    var other = new IrLocal("other", IrType.I32);
    IrExpr Made(string maker, IrType union) => new IrCall(maker, union, [new IrLocalRef(which)]);
    IrFunction Public(string name, IrType type, IrExpr result) => new(name, true, type, [which], [], new IrBlock([new IrReturn(result)]));
    return new IrModule("Kinds", [
      Maker("Shape", pointOrText, (point, new IrStructNew(IrType.Struct(UnionCases.Point), [new IrConst(IrType.I32, 1), new IrConst(IrType.F64, System.BitConverter.DoubleToInt64Bits(1.5))])), (text, new IrStrConst("t"))),
      Public("ShapeTag", IrType.I32, new IrUnionTagOf(Made("Shape", pointOrText))),
      Public("ShapeY", IrType.F64, new IrFieldLoad(new IrUnionValue(Made("Shape", pointOrText), point), UnionCases.Point.Fields[1])),
      Maker("Maybe", maybe, (optional, new IrSome(new IrStrConst("x"))), (optional, new IrNone(IrType.Optional(IrType.String))), (number, new IrConst(IrType.I32, 5))),
      Public("MaybeTag", IrType.I32, new IrUnionTagOf(Made("Maybe", maybe))),
      Public("MaybeText", IrType.String, new IrCoalesce(new IrUnionValue(Made("Maybe", maybe), optional), new IrStrConst("none"))),
      Public("MaybeNumber", IrType.I32, new IrUnionValue(Made("Maybe", maybe), number)),
      new IrFunction("SameMaybe", true, IrType.Bool, [which, other], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Equal, Made("Maybe", maybe), new IrCall("Maybe", maybe, [new IrLocalRef(other)])))]))
    ]) { Types = [UnionCases.Point] };
  }

  /// <summary>A structure member, unboxed by its cast, and an optional reference, whose Nothing is its member.</summary>
  [Test, Category("Slow")]
  public void StructureAndOptionalMembers_ComputeWhatTheInterpreterComputes() {
    var module = Kinds();
    var source = Emitted(module);
    var assembly = VbNetFixtures.Load(source);
    foreach (var function in new[] { "ShapeTag", "ShapeY", "MaybeTag", "MaybeText", "MaybeNumber" })
      foreach (var which in new[] { 0, 1, 2 }) {
        var call = new PrototypeCall(function, [which]);
        Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{function}({which})\n{source}");
      }
    // An optional string compares by its characters, Nothing equal to Nothing alone.
    foreach (var (a, b) in new[] { (0, 0), (1, 1), (0, 1), (2, 2), (1, 2) }) {
      var call = new PrototypeCall("SameMaybe", [a, b]);
      Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, "SameMaybe"), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"SameMaybe({a}, {b})");
    }
  }

  /// <summary>Two values of a union with a structure member are not compared, as in the C# backend.</summary>
  [Test]
  public void ComparingAUnionWithAStructureMember_IsRefused() {
    var union = IrType.Union(IrType.Struct(UnionCases.Point), IrType.String);
    var (a, b) = (new IrLocal("a", union), new IrLocal("b", union));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(a), new IrLocalRef(b)))]))]) { Types = [UnionCases.Point] };
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.Message), Has.Some.Contains($"== of {union}"));
  }

  /// <summary>A table without the union as an Object refuses the union by name.</summary>
  [Test]
  public void ATableWithoutTheObjectUnion_RefusesIt() {
    var table = new VbNetCapabilities(VbNetCapabilities.Standard.Entries.Where(entry => entry.Name != VbNetCapabilities.UnionObject).Append(new(VbNetCapabilities.UnionObject, new System.Version(99, 0), null)));
    Assert.That(() => VisualBasicEmitter.BuildNet(Module(), VisualBasicProfile.VbNetLatest, FloatMode.Accurate, table),
      Throws.ArgumentException.With.Message.Contains($"the union '{UnionCases.Four}' has no Visual Basic representation").Or.Message.Contains($"the union '{UnionCases.NumberOrText}' has no Visual Basic representation"));
  }

  /// <summary>Two members of one .NET type, or two that may be Nothing, are not told apart by an Object.</summary>
  [Test]
  public void MembersAnObjectCannotTellApart_AreRefused() {
    var union = IrType.Union(IrType.Optional(IrType.String), IrType.String);
    var u = new IrLocal("u", union);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [u], [], new IrBlock([new IrReturn(new IrUnionTagOf(new IrLocalRef(u)))]))]);
    var problems = VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.Message);
    Assert.That(problems, Has.Some.Contains($"the union '{union}' has members a Visual Basic Object cannot tell apart"));
  }

}
