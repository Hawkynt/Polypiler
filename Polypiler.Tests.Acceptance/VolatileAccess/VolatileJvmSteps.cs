using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VolatileAccess;

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-volatile.feature</c> (#2049): javap -c of the emitted class.</summary>
[Binding, Scope(Feature = "Volatile accesses on the JVM")]
public sealed class VolatileJvmSteps(VolatileSource source) {

  private IReadOnlyList<GeneratedFile> _files = [];

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    Assert.That(JvmEmitter.Check(source.Module!), Is.Empty);
    this._files = JvmEmitter.Emit(source.Module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then("^the method calls setVolatile twice$")]
  public void SetsTwice() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-volatile-jvm-").FullName;
    try {
      var file = this._files.First(candidate => candidate.Path.EndsWith(".class", StringComparison.Ordinal) && !candidate.Path.Contains('$', StringComparison.Ordinal));
      File.WriteAllBytes(Path.Combine(work, file.Path), file.BinaryContent!);
      var (exitCode, output, error) = VolatileSource.Run("javap", ["-c", "-p", file.Path], work);
      Assert.That(exitCode, Is.Zero, error);
      var start = output.IndexOf($" {source.Function.Name}(", StringComparison.Ordinal);
      var method = output[start..];
      // The last method of the listing ends at the class's closing brace, not at a blank line.
      var end = method.IndexOf("\n\n", StringComparison.Ordinal);
      method = end < 0 ? method : method[..end];
      Assert.That(Regex.Count(method, @"invokevirtual .*java/lang/invoke/VarHandle\.setVolatile"), Is.EqualTo(2), output);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
