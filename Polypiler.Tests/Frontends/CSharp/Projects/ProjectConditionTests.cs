using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Frontends.CSharp.Projects;

/// <summary>The conditions of a project file (#4570): what MSBuild 18 says of each, and <see langword="null"/> for what is not evaluated.</summary>
[TestFixture]
public sealed class ProjectConditionTests {

  private static readonly Dictionary<string, ProjectValue> _values = new() { ["Name"] = new("net8.0"), ["On"] = new("true"), ["Odd"] = new("", "$(Odd.Trim())") };

  private static ProjectValue Value(string name) => _values.GetValueOrDefault(name, new(""));

  [TestCase("", true)]
  [TestCase("  ", true)]
  [TestCase("'$(Name)' == 'net8.0'", true)]
  [TestCase("'$(Name)' == 'NET8.0'", true)]
  [TestCase("'$(Name)'=='net9.0'", false)]
  [TestCase("'$(Name)' != 'net9.0'", true)]
  [TestCase("'$(Nothing)' == ''", true)]
  [TestCase("$(Name) == net8.0", true)]
  [TestCase("'1.0' == '1'", true)]
  [TestCase("'0x10' == '16'", true)]
  [TestCase("'0xZZ' == '16'", false)]
  [TestCase("'true' == 'ON'", true)]
  [TestCase("'no' == 'off'", true)]
  [TestCase("'true' == '1'", false)]
  [TestCase("$(On)", true)]
  [TestCase("false", false)]
  [TestCase("'a' == 'a' and 'b' == 'c'", false)]
  [TestCase("'a' == 'b' Or 'b' == 'b'", true)]
  [TestCase("'a' == 'a' or 'a' == 'a' and 'a' == 'b'", true)]
  [TestCase("('a' == 'a' or 'a' == 'a') and 'a' == 'b'", false)]
  [TestCase("'a' == 'a' AND ('b' == 'b')", true)]
  public void WhatIsKnown_IsEvaluatedAsMsBuildDoes(string condition, bool holds) => Assert.That(ProjectCondition.Holds(condition, Value), Is.EqualTo(holds));

  [TestCase("$([System.IO.File]::Exists('x'))")]
  [TestCase("'$([System.IO.File]::Exists('x'))' == 'true'")]
  [TestCase("'$([System.IO.Path]::Combine('a', 'b'))x' == 'true'")]
  [TestCase("'$(Name.Contains('8'))'")]
  [TestCase("Exists('x')")]
  [TestCase("!Exists('x')")]
  [TestCase("!$(On)")]
  [TestCase("$(Name.Contains('8'))")]
  [TestCase("'$(Odd)' == ''")]
  [TestCase("'' == '$(Odd)'")]
  [TestCase("'@(Compile)' == ''")]
  [TestCase("'%(Identity)' == ''")]
  [TestCase("'$(Name)'")]
  [TestCase("'10' > '9'")]
  [TestCase("'a' == 'a' 'b'")]
  [TestCase("'a' ==")]
  [TestCase("== 'a'")]
  [TestCase("'a' == and")]
  [TestCase("or 'a' == 'a'")]
  [TestCase("('a' == 'a'")]
  [TestCase("'a")]
  [TestCase("$(Name")]
  [TestCase("Exists('x'")]
  [TestCase("'$([A]::B('x'))")]
  [TestCase("'a' == 'a' and Exists('x')")]
  [TestCase("'a' == 'b' or Exists('x')")]
  [TestCase("Exists('x') and 'a' == 'b'")]
  [TestCase("Exists('x') or 'a' == 'a'")]
  public void AnythingElse_IsNotGuessed(string condition) => Assert.That(ProjectCondition.Holds(condition, Value), Is.Null);

  /// <summary>MSBuild stops where the left side decides, so the right one is not needed.</summary>
  [TestCase("'a' == 'b' and Exists('x')", false)]
  [TestCase("'a' == 'a' or Exists('x')", true)]
  public void WhatDoesNotDecide_NeedNotBeKnown(string condition, bool holds) => Assert.That(ProjectCondition.Holds(condition, Value), Is.EqualTo(holds));

  [TestCase("a;b; ;c%3Bd", new[] { "a", "b", "c;d" })]
  [TestCase("", new string[0])]
  public void AList_HasItsParts(string list, string[] parts) => Assert.That(ProjectText.List(list).ToArray(), Is.EqualTo(parts));

  [TestCase("$", "$")]
  [TestCase("a$b", "a$b")]
  [TestCase("50%", "50%")]
  [TestCase("x$( Name )y", "xnet8.0y")]
  public void AText_KeepsWhatIsNoProperty(string text, string expanded) => Assert.That(ProjectText.Expand(text, Value), Is.EqualTo(new ProjectValue(expanded)));

  [TestCase("$(1a)")]
  [TestCase("$(Name")]
  [TestCase("@(Compile")]
  [TestCase("$()")]
  [TestCase("$(Registry:X)")]
  public void AnExpression_IsNoProperty(string text) => Assert.That(ProjectText.Expand(text, Value), Is.EqualTo(new ProjectValue("", text)));

}
