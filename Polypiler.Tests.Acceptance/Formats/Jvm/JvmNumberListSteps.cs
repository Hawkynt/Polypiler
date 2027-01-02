using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-number-lists.feature</c> (#3054, #3699): the classes read by javap and run by java; the values are those node prints.</summary>
[Binding, Scope(Feature = "Lists of numbers on the JVM")]
public sealed class JvmNumberListSteps {

  private static readonly IrType _numbers = IrType.Array(IrType.I32);

  private Func<(IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics)> _import = () => (null, []);
  private DirectoryInfo? _work;

  [Given("^the JavaScript$")]
  public void JavaScript(string source) => this._import = () => {
    var imported = JavaScriptFrontend.Import("Lists.mjs", source);
    return (imported.Module, imported.Diagnostics);
  };

  [Given("^the C# list method \"(.*)\"$")]
  public void CSharp(string method) => this._import = () => {
    var imported = CSharpFrontend.Import("Lists.cs", $"using System.Collections.Generic; public static class Lists {{ public {method} }}");
    return (imported.Module, imported.Diagnostics);
  };

  [Given("^a module whose function makes a list of the array literal 3, n, 5, writes 9 to its first element and returns the sum$")]
  public void ListOfALiteral() {
    var n = new IrLocal("n", IrType.I32);
    var list = new IrLocal("list", IrType.List(IrType.I32));
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, _numbers, [I32(3), new IrLocalRef(n), I32(5)]);
    this.Runs(n, list, made, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Add, At(list, 0), At(list, 1)), At(list, 2)));
  }

  [Given("^a module whose function makes a list of its array parameter, writes 9 to the first element of the list and returns the first of the array$")]
  public void ListOfTheParameter() {
    var numbers = new IrLocal("numbers", _numbers);
    this.Runs(numbers, new("list", IrType.List(IrType.I32)), new IrLocalRef(numbers), new IrArrayLoad(new IrLocalRef(numbers), I32(0)));
  }

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrCollection At(IrLocal list, int index) => new(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list), I32(index)]);

  private void Runs(IrLocal parameter, IrLocal list, IrExpr array, IrExpr result) {
    var body = new IrBlock([
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListFromArray, list.Type, [array])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [new IrLocalRef(list), I32(0), I32(9)])),
      new IrReturn(result)
    ]);
    this._import = () => (new("Lists", [new IrFunction("Run", true, IrType.I32, [parameter], [list], body)]), []);
  }

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var (module, diagnostics) = this._import();
    Assert.That(module, Is.Not.Null, string.Join("; ", diagnostics.Select(diagnostic => diagnostic.Message)));
    var legal = JvmEmitter.Legalize(module! with { Name = "Lists" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-lists-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);
  }

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

  private IEnumerable<string> Classes => this._work!.EnumerateFiles("*.class").Select(file => file.Name).Order(StringComparer.Ordinal);

  private string[] Called(string method, IEnumerable<string> arguments) {
    var calls = string.Concat(arguments.Select(argument => $"    try {{ System.out.println(Lists.{method}({argument})); }} catch (RuntimeException problem) {{ System.out.println(problem); }}\n"));
    File.WriteAllText(Path.Combine(this._work!.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n");
    return JvmTools.Harness(this._work!.FullName).Split('\n');
  }

  [Then("^no class of it calls valueOf of a box$")]
  public void NoBox() {
    Assert.That(this.Classes, Does.Contain("Lists$IntList.class").Or.Contain("Lists$DoubleList.class").Or.Contain("Lists$ByteList.class"));
    var code = JvmTools.Listing(this._work!.FullName, ["-p", "-c", .. this.Classes]);
    Assert.That(code, Does.Contain("invokevirtual").And.Not.Match(@"Method java/lang/\w+\.valueOf:"));
  }

  [Then("^the translation has no list class of its own$")]
  public void NoListClass() => Assert.That(this.Classes, Is.EqualTo(new[] { "Lists.class" }));

  [Then(@"^java prints ""(.*)"" for (\w+) of ([\d, and]+?)(?:, as node does)?$")]
  public void Prints(string printed, string method, string arguments)
    => Assert.That(this.Called(method, arguments.Replace("and", ",", StringComparison.Ordinal).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)), Is.EqualTo(printed.Split(' ')));

  [Then("^java prints ([0-9]+) for Run of an array of 1 and 2$")]
  public void PrintsForAnArray(string printed) => Assert.That(this.Called("Run", ["new int[] { 1, 2 }"]), Is.EqualTo(new[] { printed }));

  [Then("^the class of the module (never calls|calls) \"(.*)\"$")]
  public void Calls(string calls, string method) {
    var code = JvmTools.Listing(this._work!.FullName, ["-p", "-c", "Lists.class"]);
    Assert.That(code, calls == "calls" ? Does.Contain($".{method}:") : Does.Not.Contain($".{method}:"));
  }

  [Then("^the class of the module makes the list (with its|without a) size$")]
  public void Size(string size) {
    var code = JvmTools.Listing(this._work!.FullName, ["-p", "-c", "Lists.class"]);
    Assert.That(code, Does.Contain($"IntList.\"<init>\":{(size == "with its" ? "(I)V" : "()V")}"));
  }

  [Then(@"^(\w+) of (\d+) throws (\S+) with ""(.*)""$")]
  public void Throws(string method, string argument, string exception, string message)
    => Assert.That(this.Called(method, [argument]), Is.EqualTo(new[] { $"{exception}: {message}" }));

}
