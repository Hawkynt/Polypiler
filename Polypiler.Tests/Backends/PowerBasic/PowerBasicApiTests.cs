using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>The public surface of the PowerBASIC backend: its profiles, its names, its target pass and the entry points of the emitter.</summary>
[TestFixture]
public sealed class PowerBasicApiTests {

  private static IrModule Legalized(string methods)
    => PowerBasicEmitter.Legalize(PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods)), () => PrecomputedImplementations.Module, PowerBasicProfile.Default);

  [TestCase(null, "powerbasic/pb35")]
  [TestCase("powerbasic", "powerbasic/pb35")]
  [TestCase("PowerBASIC", "powerbasic/pb35")]
  [TestCase("powerbasic/pb35", "powerbasic/pb35")]
  [TestCase("POWERBASIC/PB36", "powerbasic/pb36")]
  public void Profile_IsReadFromItsName(string? name, string expected) {
    Assert.That(PowerBasicProfile.TryParse(name, out var profile, out var error), Is.True);
    Assert.That((profile!.Name, profile.ToString(), error), Is.EqualTo((expected, expected, (string?)null)));
    Assert.That(PowerBasicProfile.Parse(name), Is.SameAs(profile));
  }

  [TestCase("powerbasic/pb37")]
  [TestCase("pb35")]
  [TestCase("")]
  public void UnknownProfile_IsRefusedWithTheNamesThatAre(string name) {
    Assert.That(PowerBasicProfile.TryParse(name, out var profile, out var error), Is.False);
    Assert.That((profile, error), Is.EqualTo(((PowerBasicProfile?)null, $"unknown PowerBASIC profile '{name}'; expected powerbasic/pb35, powerbasic/pb36")));
    Assert.That(() => PowerBasicProfile.Parse(name), Throws.ArgumentException.With.Message.Contains("unknown PowerBASIC profile"));
  }

  [Test]
  public void Profiles_SayTheirDialect() {
    Assert.That(PowerBasicProfile.All.Select(profile => (profile.Dialect, profile.Title, profile.IsExperimental)), Is.EqualTo(new[] {
      ("pb35", "PowerBASIC 3.5 for DOS", false), ("pb36", "PowerBASIC 3.6 (experimental)", true) }));
    Assert.That(PowerBasicProfile.Names, Is.EqualTo(new[] { "powerbasic/pb35", "powerbasic/pb36" }));
    Assert.That(PowerBasicProfile.Default, Is.SameAs(PowerBasicProfile.Pb35));
  }

  [TestCase("Count", "Count")]
  [TestCase("Ns.Inner.Count", "Count")]
  [TestCase("a-b", "a_b")]
  [TestCase("_x_", "x")]
  [TestCase("___", "value")]
  [TestCase("9lives", "x9lives")]
  [TestCase("print", "print_")]
  [TestCase("Nothing", "Nothing_")]
  [TestCase("qword", "qword_")]
  [TestCase("Try", "Try_")]
  [TestCase("PlyWrap", "PlyWrap_")]
  [TestCase("abcdefghijabcdefghijabcdefghijabcdefghij", "abcdefghijabcdefghijabcdefghijabcdefghij")]
  [TestCase("abcdefghijabcdefghijabcdefghijabcdefghijK", "abcdefghijabcdefghijabcdefghijabcdefghij")]
  public void Valid_MakesAPowerBasicName(string name, string expected)
    => Assert.That(PowerBasicNaming.Valid(name, "value"), Is.EqualTo(expected));

  [TestCase("Prototype.Crc32", "CRC32.BAS")]
  [TestCase("RunLength", "RUNLENGT.BAS")]
  [TestCase("", "MODULE.BAS")]
  public void FileName_IsADosName(string name, string expected)
    => Assert.That(PowerBasicNaming.FileName(name), Is.EqualTo(expected));

  [Test]
  public void Free_CountsUpFromTwo() {
    Assert.That(PowerBasicNaming.Free("tmp", _ => false), Is.EqualTo("tmp"));
    Assert.That(PowerBasicNaming.Free("tmp", name => name is "tmp" or "tmp2"), Is.EqualTo("tmp3"));
    Assert.That(() => PowerBasicNaming.Free(null!, _ => false), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicNaming.Free("tmp", null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicNaming.Valid(null!, "value"), Throws.ArgumentNullException);
    Assert.That(PowerBasicNaming.Module("Ns.M"), Is.EqualTo("M"));
  }

  [Test]
  public void UnusedHelpers_AreRemoved_AndWhatOnlyTheyCalled() {
    PbProcedure Helper(string name, params PbStatement[] body) => new(name, [], null, body) { IsHelper = true };
    var own = new PbProcedure("Own", [], null, [
      new PbIf([new(new PbName("c"), [new PbCallStatement("Used", [])])], [new PbAssign(new PbName("x"), new PbCall(new PbName("Else"), []))]),
      new PbSelect(new PbName("v"), [new([new(new PbName("Case"))], [])], [new PbAssign(new PbName("x"), new PbName("Default"))]),
      new PbDoLoop(new(false, new PbName("Pre")), new(true, new PbName("Post")), []),
      new PbReDim(new PbName("a"), new(new PbInteger(0), new PbName("Upper"))),
      new PbShift(true, new PbName("s"), new PbName("Count")),
      new PbError(new PbName("Number")),
      new PbPrint(new PbMember(new PbName("Member"), "m")),
      new PbRead(new PbName("Read")),
      new PbAssign(new PbName("y"), new PbBinary(new PbUnary("-", new PbName("Unary")), "+", new PbArrayArgument("Array"))),
      new PbExit("SUB")
    ]);
    var main = new PbMain([new PbCallStatement("FromMain", [])]);
    string[] used = ["Used", "Else", "Case", "Default", "Pre", "Post", "Upper", "Count", "Number", "Member", "Read", "Unary", "Array", "FromMain"];
    var tree = new PbModule("M", [], [own, main, .. used.Select(name => Helper(name)), Helper("Unused", new PbCallStatement("OnlyUnused", [])), Helper("OnlyUnused"), new PbData(["1"])]);
    var applied = new List<string>();
    var pass = new PowerBasicUnusedDeclarations();
    var result = pass.Run(tree, PowerBasicProfile.Default, applied.Add);
    Assert.That(result.Declarations.OfType<PbProcedure>().Select(procedure => procedure.Name), Is.EqualTo((string[])["Own", .. used]));
    Assert.That(applied, Is.EqualTo(new[] { "removed the helper Unused, which nothing calls", "removed the helper OnlyUnused, which nothing calls" }));
    Assert.That(pass.Run(result, PowerBasicProfile.Default, applied.Add), Is.SameAs(result));
    Assert.That((pass.Id, pass.Name), Is.EqualTo(("O0501", "unused declaration removal")));
    Assert.That(() => pass.Run(null!, PowerBasicProfile.Default, applied.Add), Throws.ArgumentNullException);
    Assert.That(() => pass.Run(tree, PowerBasicProfile.Default, null!), Throws.ArgumentNullException);
    Assert.That(PowerBasicTargetPasses.Pipeline.Ids, Is.EqualTo(new[] { "O0501" }));
  }

  [Test]
  public void Emit_WritesOneFileNamedAfterTheModule() {
    var module = Legalized("public static int F(int a) => a;");
    var file = PowerBasicEmitter.Emit(module).Single();
    Assert.That(file.Path, Is.EqualTo(PowerBasicEmitter.FileName(module)));
    Assert.That(file.Content, Does.StartWith("' Snippet: generated by polypiler."));
    Assert.That(PbSyntaxReader.Module("Snippet", file.Content).Declarations.OfType<PbProcedure>().Select(procedure => procedure.Name), Has.Member("F&"));
    Assert.That(PowerBasicEmitter.FunctionNames(module)["F"], Is.EqualTo("F&"));
  }

  [Test]
  public void Passes_RunOnlyWhereTheOptionsLetThem() {
    // Without a public function nothing calls the initializer of the global.
    var module = Legalized("private static int g = 1; private static int H() => g;");
    var built = PowerBasicEmitter.Build(module, PowerBasicProfile.Default, TargetPassOptions.Default);
    var unpassed = PowerBasicEmitter.Build(module, PowerBasicProfile.Default, TargetPassOptions.None);
    Assert.That(built.Tree.Declarations.OfType<PbProcedure>().Count(procedure => procedure.IsHelper), Is.Zero);
    Assert.That(unpassed.Tree.Declarations.OfType<PbProcedure>().Count(procedure => procedure.IsHelper), Is.GreaterThan(0));
    Assert.That(built.Applications, Is.Not.Empty.And.All.Property("Id").EqualTo("O0501"));
  }

  [Test]
  public void Emit_RefusesAModuleThatCheckRefuses() {
    var module = Legalized("public struct P { public int X; } public static void F(P p) { }");
    Assert.That(PowerBasicEmitter.Check(module, PowerBasicProfile.Default).Select(problem => problem.Code), Has.All.EqualTo(PowerBasicEmitter.TypeUnsupported));
    Assert.That(() => PowerBasicEmitter.Emit(module), Throws.ArgumentException.With.Message.Contains("cannot be emitted"));
  }

  [Test]
  public void Check_ReportsTheVerifierFirst() {
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.F64, 0))]))]);
    Assert.That(PowerBasicEmitter.Check(module, PowerBasicProfile.Default).Select(problem => problem.Code), Has.None.StartsWith("PLY12"));
  }

  [Test]
  public void EntryPoints_RefuseNull() {
    var module = Legalized("public static int F(int a) => a;");
    Assert.That(() => PowerBasicEmitter.FileName(null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.FunctionNames(null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Writes(null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Check(null!, PowerBasicProfile.Default), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Check(module, null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Build(null!, PowerBasicProfile.Default, TargetPassOptions.Default), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Build(module, null!, TargetPassOptions.Default), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Build(module, PowerBasicProfile.Default, null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicEmitter.Legalize(module, () => PrecomputedImplementations.Module, null!), Throws.ArgumentNullException);
  }

  [TestCase(IrIntrinsicOp.Sqrt, true)]
  [TestCase(IrIntrinsicOp.Abs, true)]
  [TestCase(IrIntrinsicOp.Floor, true)]
  [TestCase(IrIntrinsicOp.Truncate, true)]
  [TestCase(IrIntrinsicOp.Ceiling, true)]
  [TestCase(IrIntrinsicOp.Min, true)]
  [TestCase(IrIntrinsicOp.Max, true)]
  [TestCase(IrIntrinsicOp.Sign, true)]
  [TestCase(IrIntrinsicOp.RoundEven, true)]
  [TestCase(IrIntrinsicOp.RoundAway, true)]
  [TestCase(IrIntrinsicOp.FloatBits, true)]
  [TestCase(IrIntrinsicOp.BitsFloat, true)]
  [TestCase(IrIntrinsicOp.RoundHalfUp, false)]
  [TestCase(IrIntrinsicOp.Sin, false)]
  public void Writes_TheFloatOperationsOfItsTable(IrIntrinsicOp op, bool expected)
    => Assert.That(PowerBasicEmitter.Writes(new IrIntrinsic(op, IrType.F64, [new IrConst(IrType.F64, 0)])), Is.EqualTo(expected));

  [Test]
  public void Diagnostics_AreRegistered() {
    Assert.That(new[] { PowerBasicEmitter.TypeUnsupportedDescriptor, PowerBasicEmitter.InexpressibleDescriptor, PowerBasicEmitter.ControlUnsupportedDescriptor, PowerBasicEmitter.NameCollisionDescriptor }
      .Select(descriptor => descriptor.Code), Is.EqualTo(new[] { "PLY1250", "PLY1251", "PLY1255", "PLY1265" }));
    Assert.That(PowerBasicEmitter.ErrorNumbers.Values, Is.EquivalentTo(new[] { 6, 11, 9, 5, 202, 91, 13, 203 }));
    Assert.That(PowerBasicEmitter.HelperOrigins.Keys, Has.Member("PlyWrap32&"));
    Assert.That(PowerBasicEmitter.Runtime, Is.EqualTo("pb-compiler"));
  }

}
