using System;
using System.IO;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// The spans of <c>tests/features/lang/py/be-py-simple-spans.feature</c> (#4573): <c>polypiler translate</c>
/// from C#, the text of the Python and what CPython makes of a call.
/// </summary>
[Binding, Scope(Feature = "Short Python for simple spans")]
public sealed class SimpleSpanSteps : IDisposable {

  private readonly string _folder = Directory.CreateTempSubdirectory("polypiler-py-spans-").FullName;

  private string Output => Path.Combine(this._folder, "out");

  public void Dispose() => Directory.Delete(this._folder, true);

  [Given("^the span method \"(.*)\"$")]
  public void TheMethod(string method) => File.WriteAllText(Path.Combine(this._folder, "Spans.cs"), $"using System;\n\npublic static class Spans {{\n  public static {method}\n}}\n");

  [When("^the span method is translated to Python$")]
  public void Translate() {
    var (exitCode, output) = Toolchain.RunPolypiler(this._folder, "translate", "Spans.cs", "--from", "csharp", "--to", "python", "--output", "out");
    Assert.That(exitCode, Is.Zero, output);
  }

  [Then("^the Python of the span method contains \"(.*)\"$")]
  public void Contains(string text) => Assert.That(File.ReadAllText(Path.Combine(this.Output, "spans.py")), Does.Contain(text));

  [Then("^the Python of the span method does not contain \"(.*)\"$")]
  public void DoesNotContain(string text) => Assert.That(File.ReadAllText(Path.Combine(this.Output, "spans.py")), Does.Not.Contain(text));

  [Then("^in Python \"(.*)\" is \"(.*)\"$")]
  public void Gives(string expression, string value) {
    var run = this.Run($"from spans import *\nprint({expression})\n");
    Assert.That((run.ExitCode, run.StandardOutput.Trim()), Is.EqualTo((0, value)), run.StandardError);
  }

  [Then("^in Python \"(.*)\" raises \"(.*)\"$")]
  public void Raises(string expression, string exception) {
    var run = this.Run($"from spans import *\ntry:\n    print({expression})\nexcept Exception as raised:\n    print(type(raised).__name__)\n");
    Assert.That((run.ExitCode, run.StandardOutput.Trim()), Is.EqualTo((0, exception)), run.StandardError);
  }

  private ProcessResult Run(string program) {
    new RequiresToolchainAttribute("python").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var script = Path.Combine(this.Output, "run.py");
    File.WriteAllText(script, program);
    return new ProcessRunner().Run([OperatingSystem.IsWindows() ? "python" : "python3", script], TimeSpan.FromMinutes(1));
  }

}
