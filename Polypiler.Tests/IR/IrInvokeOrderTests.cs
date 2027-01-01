using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// #3744: a block value in an argument of a function value's call keeps JavaScript's order on the interpreter,
/// after the lowering and in the C# build, with the values node 22 gives.
/// </summary>
[TestFixture]
public sealed class IrInvokeOrderTests {

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("order.js", InvokeOrderCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  [Test]
  public void TheAssignment_IsABlockValueInAnArgumentOfAnInvoke() {
    var invokes = Imported().Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrInvoke>();
    Assert.That(invokes.Any(invoke => invoke.Arguments.Skip(1).Any(argument => IrTree.Nodes(argument).OfType<IrBlockValue>().Any())), Is.True);
  }

  [Test]
  public void TheInterpreter_AndTheLoweredModule_GiveWhatNodeGives() {
    var module = Imported();
    var lowered = IrBlockValues.Lower(module, IrBlockValueForms.None);
    Assert.That(lowered.Functions.Any(IrBlockValues.Holds), Is.False);
    foreach (var (argument, value) in InvokeOrderCases.Node) {
      var call = new PrototypeCall("ordered", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(value), $"interpreter, k = {argument}");
      Assert.That(PrototypeFixture.InterpretedOutcome(lowered, call), Is.EqualTo(value), $"lowered, k = {argument}");
    }
  }

  [Test]
  public void TheCSharpBuild_GivesWhatNodeGives() {
    var legalized = CSharpEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    Assert.That(CSharpEmitter.Check(legalized, CSharpProfile.Default), Is.Empty);
    var built = GeneratedCSharp.Compile(CSharpEmitter.Emit(legalized, CSharpProfile.Default).Single().Content, false);
    foreach (var (argument, value) in InvokeOrderCases.Node)
      Assert.That(built.Outcome(new PrototypeCall("ordered", [argument])), Is.EqualTo(value), $"k = {argument}");
  }

}
