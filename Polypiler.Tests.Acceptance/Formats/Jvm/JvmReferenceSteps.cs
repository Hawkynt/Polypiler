using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Jvm;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-references.feature</c> (#3104).</summary>
[Binding, Scope(Feature = "Parameters passed by reference on the JVM")]
public sealed class JvmReferenceSteps {

  private static readonly Type _compiled = typeof(Polypiler.Fixtures.Prototype.References.StorageReferences);

  /// <summary>Every call of the fixture: each place, two references to one, out and in, an index inside and outside the array.</summary>
  private static readonly (string Method, int Argument)[] _calls = [
    ("Local", 1), ("Element", 0), ("Element", 2), ("Field", 4), ("Static", 3), ("Aliased", 1), ("Out", 9), ("Out", 8), ("In", 5), ("Outside", 1), ("Outside", 2)
  ];

  private IrModule? _module;
  private DirectoryInfo? _work;
  private string[] _printed = [];

  [Given("^the fixture of the storage references for the JVM$")]
  public void Fixture() => this._module = PrototypeFixture.Imported("references/StorageReferences");

  [Given("^the C# with references \"(.*)\"$")]
  public void CSharp(string members) {
    var imported = CSharpFrontend.Import("Refs.cs", $"public static class Refs {{ {members} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    this._module = imported.Module;
  }

  /// <summary><c>static int f(int n) { ReadOnlySpan&lt;int&gt; a = …; return Next(ref a) * 10 + a[n]; }</c>, where <c>Next</c> gives the first element and moves the span on by one.</summary>
  [Given("^a function that reads the first of 3, 5 and 8 through a span passed by reference((?: whose elements are reinterpreted)?)$")]
  public void Span(string reinterpreted) {
    var span = IrType.ReadOnlySpan(IrType.I32);
    var (n, first, a) = (new IrLocal("n", IrType.I32), new IrLocal("first", IrType.I32), new IrLocal("a", span));
    var reference = a with { Mode = IrLocalMode.Ref };
    static IrConst I(int value) => new(IrType.I32, value);
    IrExpr elements = new IrIntrinsic(IrIntrinsicOp.ViewOf, span, [new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I(3), I(5), I(8)])]);
    if (reinterpreted.Length > 0)
      elements = new IrIntrinsic(IrIntrinsicOp.Reinterpret, span, [elements]);

    var next = new IrFunction("Next", false, IrType.I32, [reference], [first], new([
      new IrDeclare(first, new IrArrayLoad(new IrRefLoad(reference), I(0))),
      new IrRefStore(reference, new IrIntrinsic(IrIntrinsicOp.Slice, span, [new IrRefLoad(reference), I(1)])),
      new IrReturn(new IrLocalRef(first))
    ]));
    this._module = new("Refs", [new("f", true, IrType.I32, [n], [a], new([
      new IrDeclare(a, elements),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrCall("Next", IrType.I32, [new IrRef(new IrLocalRef(a))]), I(10)), new IrArrayLoad(new IrLocalRef(a), new IrLocalRef(n))))
    ])), next]);
  }

  [Then("^the JVM backend refuses it: \"(.*)\"$")]
  public void Refuses(string message)
    => Assert.That(JvmEmitter.Check(JvmEmitter.Legalize(this._module!, () => PrecomputedImplementations.Module)).Select(problem => problem.Message), Does.Contain(message));

  [When("^java runs its translation$")]
  public void RunsTheFixture() => this.Run(_calls);

  [When(@"^java runs f of (\d+)$")]
  public void Runs(int argument) => this.Run([("f", argument)]);

  private void Run((string Method, int Argument)[] calls) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));

    var legal = JvmEmitter.Legalize(this._module! with { Name = "Refs" }, () => PrecomputedImplementations.Module);
    this._work = Directory.CreateTempSubdirectory("polypiler-jvm-references-");
    foreach (var file in JvmEmitter.Emit(legal, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
      File.WriteAllBytes(Path.Combine(this._work.FullName, file.Path), file.BinaryContent!);

    var body = string.Concat(calls.Select(call => $"    try {{ System.out.println(Refs.{call.Method}({call.Argument})); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n"));
    File.WriteAllText(Path.Combine(this._work.FullName, "Harness.java"), $"public class Harness {{\n  public static void main(String[] args) {{\n{body}  }}\n}}\n");
    this._printed = JvmTools.Harness(this._work!.FullName).Split('\n');
  }

  [Then("^every method of it has the outcome of the compiled fixture$")]
  public void AsCompiled() => Assert.That(this._printed, Is.EqualTo(_calls.Select(call => Compiled(call.Method, call.Argument))));

  private static string Compiled(string method, int argument) {
    try {
      return Convert.ToString(_compiled.GetMethod(method)!.Invoke(null, [argument]), CultureInfo.InvariantCulture)!;
    } catch (TargetInvocationException thrown) when (thrown.InnerException is IndexOutOfRangeException) {
      return "java.lang.ArrayIndexOutOfBoundsException";
    }
  }

  [Then("^it prints \"(.*)\", as in .NET$")]
  public void Prints(string printed) => Assert.That(this._printed, Is.EqualTo(new[] { printed }));

  [Then("^javap shows the method \"(.*)\"$")]
  public void Declares(string method) => Assert.That(JvmTools.Listing(this._work!.FullName, "-p", "Refs.class"), Does.Contain(method));

  [Then("^the translation makes no closure$")]
  public void NoClosure() => Assert.That(this._work!.EnumerateFiles("Refs*.class").Select(file => file.Name), Is.EqualTo(new[] { "Refs.class" }));

  [AfterScenario]
  public void Clean() => this._work?.Delete(true);

}
