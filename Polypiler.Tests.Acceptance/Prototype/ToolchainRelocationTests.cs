using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Verification.Manifests;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Acceptance.Prototype;

/// <summary>How a kept in-process translation's manifest is moved to another output directory (#1737).</summary>
[TestFixture, Category("EndToEnd")]
[Layer("core")]
public sealed class ToolchainRelocationTests {

  [TestCase("/a/b/X.cs", "../../c/X.cs")]
  [TestCase("/a/b c/X.cs", "../b c/X.cs")]
  [TestCase("/a/b\"c/X.cs", "/a/b\\c/X.cs")]
  [TestCase("../X.cs", "/abs/X.cs")]
  [TestCase("/abs/X.cs", "../X.cs")]
  public void TheSourceIsReplacedInItsStringAndInTheCommandLine(string from, string to) {
    var relocated = Toolchain.Relocated(Manifest(from), from, to);
    Assert.That(Encoding.UTF8.GetString(relocated), Is.EqualTo(Encoding.UTF8.GetString(Manifest(to))));
  }

  [Test]
  public void ARelocationThereAndBackGivesTheManifestItStartedFrom() {
    const string Mark = "\u0001manifest-input\u0001";
    var original = Manifest("../../Working Copies/X.cs");
    var marked = Toolchain.Relocated(original, "../../Working Copies/X.cs", Mark);
    Assert.That(Encoding.UTF8.GetString(marked), Does.Not.Contain("Working Copies"));
    Assert.That(Toolchain.Relocated(marked, Mark, "../../Working Copies/X.cs"), Is.EqualTo(original));
  }

  [Test]
  public void ADifferentSourceIsLeftAlone() {
    var manifest = Manifest("/a/b c/Y.cs");
    Assert.That(Toolchain.Relocated(manifest, "/a/b c/X.cs", "/z/X.cs"), Is.EqualTo(manifest));
  }

  /// <summary>The parts of a manifest that name the source, written as the manifest writer writes them.</summary>
  private static byte[] Manifest(string source) {
    var tree = new JsonObject {
      ["inputs"] = new JsonArray(new JsonObject { ["path"] = source }),
      ["commands"] = new JsonObject { ["build"] = CliContext.Invocation(["translate", source, "--to", "javascript"]) }
    };
    return Encoding.UTF8.GetBytes(CanonicalJson.Serialize(tree));
  }

}
