using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A refusal inside a probe of the lowering surfaces as itself: a step that sets the pending statements aside,
/// as <c>mapValues</c> does, and is refused before it puts them back no longer leaves the probe to restore fewer
/// than it saved, which threw an <see cref="ArgumentOutOfRangeException"/> in place of the refusal.
/// </summary>
[TestFixture]
public sealed class KotlinProbeRefusalTests {

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics);
  }

  // A map before it leaves statements pending; the outer mapValues probes its receiver, the inner one, whose lambda is refused.
  [TestCase("fun f(): String = \"\" + listOf(1).map { it + 1 } + mapOf(\"a\" to 1).mapValues { it.value.run { x -> this + 1 } }.mapValues { it.value }\n", "its lambda sees its receiver as this")]
  [TestCase("fun f(): String {\n  val n = listOf(1).map { it + 1 }.size + mapOf(\"a\" to 1).mapValues { it.value.run { x -> this + 1 } }.mapValues { it.value }.size\n  return \"$n\"\n}\n", "its lambda sees its receiver as this")]
  public void ARefusalInAProbe_IsItself(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
