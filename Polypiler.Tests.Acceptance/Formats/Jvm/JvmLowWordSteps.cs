using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.VolatileAccess;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Formats.Jvm;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-low-words.feature</c> (#3259): the emitted class run by a Java program and listed by javap.</summary>
[Binding, Scope(Feature = "Low words of 64-bit arithmetic on the JVM")]
public sealed class JvmLowWordSteps {

  private IrModule? _module;
  private string _arguments = "";
  private string _printed = "";
  private string[] _listing = [];

  private static IrConvert To(IrType type, IrExpr value) => new(type, value, IrConversion.Wrap);

  private static IrConst I64(long value) => new(IrType.I64, value);

  [Given("^a module whose function adds the elements i \\* 4 \\+ 1 and i \\* 4 \\+ 2 of an array, computed in 64 bits$")]
  public void TwoElements() {
    var table = new IrLocal("table", IrType.Array(IrType.I32));
    var i = new IrLocal("i", IrType.I32);
    IrArrayLoad Element(long offset) => new(new IrLocalRef(table), To(IrType.I32, new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, To(IrType.I64, new IrLocalRef(i)), I64(4)), I64(offset))));
    this.Returns([table, i], new IrBinary(IrBinaryOp.Add, Element(1), Element(2)));
    this._arguments = "new int[] { 1, 2, 3, 4, 5, 6, 7, 8 }, ";
  }

  [Given("^a module whose function cuts the quotient of ([0-9]+) and x to 32 bits$")]
  public void AQuotient(long dividend) {
    var x = new IrLocal("x", IrType.I64);
    this.Returns([x], To(IrType.I32, new IrBinary(IrBinaryOp.Divide, I64(dividend), new IrLocalRef(x))));
  }

  private void Returns(IrLocal[] parameters, IrExpr value)
    => this._module = new("LowWords", [new IrFunction("Run", true, IrType.I32, parameters, [], new IrBlock([new IrReturn(value)]))]);

  [When("^it is translated to JVM bytecode and run by java with ([0-9]+)$")]
  public void Run(int value) {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-jvm-low-").FullName;
    try {
      foreach (var file in JvmEmitter.Emit(this._module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }))
        File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);

      File.WriteAllText(Path.Combine(work, "Harness.java"), $$"""
        public class Harness {
          public static void main(String[] args) { System.out.println(LowWords.Run({{this._arguments}}{{value}})); }
        }
        """);
      Succeeds("javac", ["-cp", ".", "Harness.java"], work);
      this._printed = Succeeds("java", ["-Xverify:all", "-XX:-UsePerfData", "-cp", ".", "Harness"], work).Trim();
      this._listing = Succeeds("javap", ["-p", "-c", "LowWords.class"], work).Split('\n');
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string Succeeds(string tool, string[] arguments, string work) {
    var (exitCode, output, error) = VolatileSource.Run(tool, arguments, work);
    Assert.That(exitCode, Is.Zero, error);
    return output;
  }

  [Then("^java prints (-?[0-9]+)$")]
  public void Prints(string expected) => Assert.That(this._printed, Is.EqualTo(expected));

  [Then("^the class has ([0-9]+) of (\".+\")$")]
  public void Has(int count, string instructions) {
    foreach (var instruction in Regex.Matches(instructions, "[a-z0-9]+(?=\")").Select(match => match.Value))
      Assert.That(this._listing.Count(line => Regex.IsMatch(line, $@":\s+{instruction}\s*$")), Is.EqualTo(count), instruction);
  }

}
