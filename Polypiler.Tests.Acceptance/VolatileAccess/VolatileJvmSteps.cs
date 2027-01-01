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

/// <summary>The steps of <c>tests/features/formats/fmt-jvm-volatile.feature</c> (#2049): javap -c of the emitted classes.</summary>
[Binding, Scope(Feature = "Volatile accesses on the JVM")]
public sealed class VolatileJvmSteps(VolatileSource source) {

  private IReadOnlyList<GeneratedFile> _files = [];

  [When("^it is translated to JVM bytecode$")]
  public void Translated() {
    Assert.That(JvmEmitter.Check(source.Module!), Is.Empty);
    this._files = JvmEmitter.Emit(source.Module!, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
  }

  [Then("^the function calls setVolatile of the view twice, which stores through the VarHandle$")]
  public void SetsTwice() {
    new RequiresToolchainAttribute("jdk").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-volatile-jvm-").FullName;
    try {
      foreach (var written in this._files.Where(candidate => candidate.Path.EndsWith(".class", StringComparison.Ordinal)))
        File.WriteAllBytes(Path.Combine(work, written.Path), written.BinaryContent!);

      var function = Method(work, this._files.First(candidate => candidate.Path.EndsWith(".class", StringComparison.Ordinal) && !candidate.Path.Contains('$', StringComparison.Ordinal)).Path, source.Function.Name);
      Assert.That(Regex.Count(function, @"invokevirtual .*\$Span_B\.setVolatile:"), Is.EqualTo(2), function);
      var store = Method(work, this._files.Single(candidate => candidate.Path.EndsWith("$Span_B.class", StringComparison.Ordinal)).Path, "setVolatile");
      Assert.That(Regex.Count(store, @"invokevirtual .*java/lang/invoke/VarHandle\.setVolatile"), Is.EqualTo(1), store);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The code of one method as <c>javap -c</c> lists it.</summary>
  private static string Method(string folder, string classFile, string name) {
    var (exitCode, output, error) = VolatileSource.Run("javap", ["-c", "-p", classFile], folder);
    Assert.That(exitCode, Is.Zero, error);
    var start = output.IndexOf($" {name}(", StringComparison.Ordinal);
    Assert.That(start, Is.Not.Negative, output);
    var method = output[start..];
    // The last method of the listing ends at the class's closing brace, not at a blank line.
    var end = method.IndexOf("\n\n", StringComparison.Ordinal);
    return end < 0 ? method : method[..end];
  }

}
