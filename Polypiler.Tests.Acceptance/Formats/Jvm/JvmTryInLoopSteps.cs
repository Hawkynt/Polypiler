using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-try-in-loops.feature</c> (#2992): the class javac writes, read and run beside java.</summary>
[Binding, Scope(Feature = "Loops with exception handlers from JVM bytecode")]
public sealed class JvmTryInLoopSteps {

  private const string Thrown = "/ by zero";

  private string _behind = "";
  private string[] _java = [];
  private string[] _read = [];

  [Given(@"^a Java method that adds 10 / \(i - 2\) for each i below n and 1000 where the division throws$")]
  public void FallsThrough() => this._behind = "";

  [Given("^a Java method whose loop divides by zero behind a try that catches ArithmeticException$")]
  public void ThrowsBehind() => this._behind = "s += 100 / (i - 7);";

  [When(@"^its class is read and run for n from 0 to (\d+)$")]
  public void Run(int last) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-try-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "Sum.java"), $$"""
        public class Sum {
          public static int of(int n) { int s = 0, i = 0; while (i < n) { try { s += 10 / (i - 2); } catch (ArithmeticException e) { s += 1000; } {{this._behind}} i++; } return s; }
        }
        """);
      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) { for (int n = 0; n <= {{last}}; n++) try { System.out.println(Sum.of(n)); } catch (ArithmeticException e) { System.out.println("{{Thrown}}"); } }
        }
        """);
      Succeeds("javac", ["Sum.java", "Harness.java"], work);
      this._java = Succeeds("java", ["-XX:-UsePerfData", "-cp", ".", "Harness"], work).Replace("\r\n", "\n").Trim().Split('\n');
      var imported = JvmFrontend.Import("Sum.class", File.ReadAllBytes(Path.Combine(work, "Sum.class")));
      Assert.That(imported.Diagnostics, Is.Empty);
      this._read = [.. Enumerable.Range(0, last + 1).Select(n => Call(imported.Module!, n))];
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Call(IrModule module, int n) {
    try {
      return IrInterpreter.Call(module, "of", [n])!.ToString()!;
    } catch (IrException thrown) when (thrown.Class == IrExceptionClass.DivideByZeroException || thrown.Class == IrExceptionClass.ArithmeticException) {
      return Thrown;
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^every result is the one java gives$")]
  public void AsJava() => Assert.That(this._read, Is.EqualTo(this._java));

  [Then(@"^the method throws for n = (\d+)$")]
  public void Throws(int n) => Assert.That(this._read[n], Is.EqualTo(Thrown));

}
