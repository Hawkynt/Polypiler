using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Architecture;

/// <summary>
/// No attribute argument of the test projects holds an unpaired surrogate, which would reach the test as
/// U+FFFD (#3824); and the check itself on small sources, where <c>HIGH</c> stands for the character U+D83D itself.
/// </summary>
[TestFixture]
public sealed class AttributeTextTests {

  /// <summary>The repository: every C# source of the two test projects.</summary>
  [Test]
  public void NoAttributeArgumentOfTheTests_HoldsAnUnpairedSurrogate() {
    var sources = new[] { "Polypiler.Tests", "Polypiler.Tests.Acceptance" }
      .SelectMany(project => Directory.EnumerateDirectories(Path.Combine(DocumentationChecks.Root, project))
        .Where(folder => Path.GetFileName(folder) is not ("bin" or "obj"))
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        .Concat(Directory.EnumerateFiles(Path.Combine(DocumentationChecks.Root, project), "*.cs")))
      .AsParallel()
      .Select(path => (Path.GetRelativePath(DocumentationChecks.Root, path).Replace('\\', '/'), File.ReadAllText(path)))
      .ToList();
    Assert.That(sources, Has.Count.GreaterThan(1000));

    var problems = AttributeText.Problems(sources);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
  }

  private static string[] Lines(params string[] sources)
    => [.. AttributeText.Problems([.. sources.Select((text, index) => ($"{(char)('a' + index)}.cs", text.Replace("HIGH", "\uD83D", StringComparison.Ordinal)))])
      .Select(problem => string.Join(':', problem.Split(':')[..2]))];

  // The argument of an attribute on the third line of a class with constants.
  [TestCase("""  "😀"  """, false)]
  [TestCase("""  "\uD83D"  """, true)]
  [TestCase("""  "\uDE00"  """, true)]
  [TestCase("""  "a\uD83D"  """, true)]
  [TestCase("""  "\uD83D😀"  """, true)]
  [TestCase("""  "\uDE00\uD83D"  """, true)]
  [TestCase("""  "퟿"  """, false)]
  [TestCase("""  ""  """, false)]
  [TestCase("""  "\uD800"  """, true)]
  [TestCase("""  "\uDBFF"  """, true)]
  [TestCase("""  "\uDC00"  """, true)]
  [TestCase("""  "\uDFFF"  """, true)]
  [TestCase("""  "\xD83D"  """, true)]
  [TestCase("""  "\\uD83D"  """, false)]
  [TestCase("""  @"\uD83D"  """, false)]
  [TestCase("""  @"HIGH"  """, true)]
  [TestCase(""""  """HIGH"""  """", true)]
  [TestCase("""  "\uD83D" + "\uDE00"  """, false)]
  [TestCase("""  ("\uD83D" + Unknown) + "\uDE00"  """, true)]
  [TestCase("""  1 + 2  """, false)]
  [TestCase("""  '\uD83D'  """, false)]
  [TestCase("""  (object)"\uD83D"  """, true)]
  [TestCase("""  1, Name = "\uD83D"  """, true)]
  [TestCase("""  new object[] { 1, "\uD83D" }  """, true)]
  [TestCase("""  new[] { "\uD83D" }  """, true)]
  [TestCase("""  ["\uD83D"]  """, true)]
  [TestCase("""  High  """, true)]
  [TestCase("""  C.High  """, true)]
  [TestCase("""  Other.High  """, false)]
  [TestCase("""  Again  """, true)]
  [TestCase("""  High + "\uDE00"  """, false)]
  [TestCase("""  $"{High}\uDE00"  """, false)]
  [TestCase("""  $"{High}!"  """, true)]
  [TestCase("""  Loop  """, false)]
  [TestCase("""  nameof(High)  """, false)]
  [TestCase("""  nameof(Field)  """, false)]
  public void AnArgument_IsReportedWhenItsStringHoldsAnUnpairedSurrogate(string argument, bool reported)
    => Assert.That(Lines($$"""
      class C { const string High = "\uD83D", Again = High; const string Loop = Loop; static readonly string[] Field = ["\uD83D"];
        [Test]
        [TestCase({{argument}})]
        public void M() { }
      }
      """), Is.EqualTo(reported ? ["a.cs:3"] : Array.Empty<string>()));

  /// <summary>A constant of another source is found by its type, through another constant, or inherited; the nearest one wins.</summary>
  [Test]
  public void AConstantOfAnotherSource_IsFollowed()
    => Assert.That(Lines(
      "class A { [TestCase(B.Again)] void M() { } }",
      "class B { public const string Again = Texts.High; }",
      """class Texts { public const string High = "\uD83D"; }""",
      "class D : Texts { [TestCase(High)] void M() { } }",
      """class E { const string High = "x"; [TestCase(High)] void M() { } }"""), Is.EqualTo(new[] { "a.cs:1", "d.cs:1" }));

  [Test]
  public void AProblem_SaysWhatToDo()
    => Assert.That(AttributeText.Problems([("a.cs", """[A("\uD83D")] class C { }""")]), Is.EqualTo(new[] { "a.cs:1: an attribute argument holds an unpaired surrogate, which reaches the test as U+FFFD; use [TestCaseSource] of a static field" }));

  [Test]
  public void NoSources_HaveNoProblem() => Assert.That(AttributeText.Problems([]), Is.Empty);

}
