using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary><c>polypiler translate --to powerbasic</c>: the file, the profile it names, and what the command refuses.</summary>
[TestFixture]
public sealed class PowerBasicCliTests {

  private static (int Status, string Errors, string? File, string? Source) Translate(string source, params string[] options) {
    var folder = Directory.CreateTempSubdirectory();
    try {
      var input = Path.Combine(folder.FullName, "Hash.cs");
      File.WriteAllText(input, source);
      var output = Path.Combine(folder.FullName, "out");
      using var errors = new StringWriter();
      var status = Program.Run(["translate", input, "--from", "csharp", "--to", "powerbasic", .. options, "--output", output], TextWriter.Null, errors);
      var file = Directory.Exists(output) ? Directory.EnumerateFiles(output, "*.BAS").SingleOrDefault() : null;
      return (status, errors.ToString(), file is null ? null : Path.GetFileName(file), file is null ? null : File.ReadAllText(file));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private const string Hash = "public static class Hash { public static int Mix(int a, int b) { return a * 31 + b; } }\n";

  [TestCase(new string[0], "powerbasic/pb35 (PowerBASIC 3.5 for DOS)")]
  [TestCase(new[] { "--profile", "powerbasic/pb36" }, "powerbasic/pb36 (PowerBASIC 3.6 (experimental))")]
  public void Translate_WritesTheModuleForTheProfile(string[] options, string header) {
    var result = Translate(Hash, options);
    Assert.That(result.Status, Is.Zero, result.Errors);
    Assert.That(result.File, Is.EqualTo("HASH.BAS"));
    Assert.That(result.Source, Does.Contain("PowerBASIC profile: " + header).And.Contain("FUNCTION Mix&(BYVAL a AS LONG, BYVAL b AS LONG)"));
  }

  [Test]
  public void UnknownProfile_IsAUsageError() {
    var result = Translate(Hash, "--profile", "powerbasic/pb40");
    Assert.That(result.Status, Is.EqualTo(2));
    Assert.That(result.Errors, Does.Contain("powerbasic/pb40"));
  }

  [Test]
  public void WhatPowerBasicCannotCarry_IsRefused_AndNoFileIsWritten() {
    var result = Translate("public static class Shapes { public struct P { public int X; } public static void Take(P p) { } }\n");
    Assert.That(result.Status, Is.Not.Zero);
    Assert.That(result.Errors, Does.Contain("PLY1250"));
    Assert.That(result.File, Is.Null);
  }

}
