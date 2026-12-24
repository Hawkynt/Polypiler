using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-long-texts.feature</c> (#3029): the text of the emitted class compared by a Java program with the one it builds.</summary>
[Binding, Scope(Feature = "Long texts on the JVM")]
public sealed class JvmLongTextSteps {

  private IrModule? _module;
  private int _count;
  private string _read = "";
  private IReadOnlyList<Diagnostic> _diagnostics = [];

  private static IrModule Module(string name, string text)
    => new("Texts", [new IrFunction(name, true, IrType.String, [], [], new IrBlock([new IrReturn(new IrStrConst(text))]))]);

  [Given(@"^a module with a text constant of (\d+) characters, character i being U\+0061 plus i modulo 26$")]
  public void Text(int count) {
    this._count = count;
    this._module = Module("Get", string.Concat(Enumerable.Range(0, count).Select(index => (char)('a' + (index % 26)))));
  }

  [Given(@"^a module with a function whose name has (\d+) characters$")]
  public void Name(int count) => this._module = Module(new string('n', count), "");

  [When("^it is translated to JVM bytecode$")]
  public void Translated() => this._diagnostics = JvmEmitter.Check(this._module!);

  [When("^it is translated to JVM bytecode and run by java$")]
  public void Run() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-texts-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"),
        $"public class Harness {{ public static void main(String[] args) {{ StringBuilder text = new StringBuilder(); for (int i = 0; i < {this._count}; ++i) text.append((char)('a' + i % 26)); System.out.print(Texts.Get().length() + \" \" + Texts.Get().equals(text.toString())); }} }}\n");
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._read = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java read the text as written$")]
  public void ReadAsWritten() => Assert.That(this._read, Is.EqualTo($"{this._count} true"));

  [Then("^it is refused with (PLY\\d+) and \"(.*)\"$")]
  public void Refused(string code, string what) {
    Assert.That(this._diagnostics, Has.Count.EqualTo(1));
    Assert.That(this._diagnostics[0].Code, Is.EqualTo(code));
    Assert.That(this._diagnostics[0].Message, Does.EndWith(what));
  }

}
