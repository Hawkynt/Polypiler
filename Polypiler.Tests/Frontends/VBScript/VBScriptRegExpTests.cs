using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>VBScript.RegExp</c> (#1895): the classes a script creating a regular expression carries, the
/// translation of its pattern when the program runs, and the matches <c>RegexExec</c> finds. The rows of
/// <see cref="_scripts"/> are what Wine's cscript prints; those of <see cref="_windows"/> are where Wine
/// differs from Microsoft's cscript, which decides them on the Windows job.
/// </summary>
[TestFixture]
public sealed class VBScriptRegExpTests {

  private const string New = "Set re = New RegExp\n";

  /// <summary>The script and the lines Wine's cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The issue's example: Test, Execute with SubMatches and For Each, Replace under Global.
    new object[] { New + "re.Pattern = \"(\\d{1,3}\\.){3}\\d{1,3}\"\nre.Global = True\nWScript.Echo re.Test(\"ip 10.0.0.1\") & \" \" & TypeName(re)\nFor Each m In re.Execute(\"1.2.3.4 and 5.6.7.8\")\n  WScript.Echo m.FirstIndex & \" \" & m.Value & \" \" & m.SubMatches(0) & \" \" & m.Length\nNext\nre.Pattern = \"\\s+\"\nWScript.Echo re.Replace(\"a  b   c\", \" \")\n",
      "True IRegExp2\n0 1.2.3.4 3. 7\n12 5.6.7.8 7. 7\na b c" },
    // Lazy quantifiers, IgnoreCase and every form of the replacement text.
    new object[] { New + "re.Pattern = \"([a-z]+?)\\s+(\\d?)\"\nre.IgnoreCase = True\nre.Global = True\nWScript.Echo re.Replace(\"ABC 1 def x\", \"[$2$1$$$&]\")\n", "[1ABC$ABC 1] [def$def ]x" },
    // MultiLine ^ and $ at a line break, \b.
    new object[] { New + "re.Pattern = \"^\\w+$\"\nre.MultiLine = True\nre.Global = True\nWScript.Echo re.Execute(\"one\" & Chr(13) & Chr(10) & \"two\").Count\nre.Pattern = \"\\bfo\"\nWScript.Echo re.Test(\"a foo\") & re.Test(\"afoo\")\n", "2\nTrueFalse" },
    // The patterns of the Rosetta Code tasks.
    new object[] { New + "re.Pattern = \"^\\s+|\\s+$\"\nre.Global = True\nWScript.Echo \"[\" & re.Replace(\"  hi there  \", \"\") & \"]\"\nre.Pattern = \"[^A-Z]\"\nWScript.Echo re.Replace(\"Hello World\", \"\")\nre.Pattern = \"\\<.+?\\>\"\nWScript.Echo re.Replace(\"a <b> c <dd>\", \"_\")\nre.Pattern = \".*?the.*\"\nre.Global = False\nWScript.Echo re.Test(\"in the end\") & re.Test(\"nothing\")\n",
      "[hi there]\nHW\na _ c _\nTrueFalse" },
    // CreateObject, Count with and without Global, the empty pattern.
    new object[] { "Set c = CreateObject(\"VBScript.RegExp\")\nc.Pattern = \"o\"\nc.Global = True\nWScript.Echo c.Execute(\"foo boo\").Count & \" \" & c.Execute(\"xyz\").Count\nc.Global = False\nWScript.Echo c.Execute(\"foo boo\").Count\nc.Pattern = \"\"\nSet ms = c.Execute(\"abc\")\nWScript.Echo ms.Count & ms(0).FirstIndex & ms(0).Length & \"|\" & ms(0).Value & \"|\"\n",
      "4 0\n1\n100||" },
    // A group without a match is Empty; $n past the groups and $0 stay text.
    new object[] { New + "re.Pattern = \"(a)|(b)\"\nSet m = re.Execute(\"b\")(0)\nWScript.Echo m.SubMatches.Count & IsEmpty(m.SubMatches(0)) & m.SubMatches(1)\nre.Pattern = \"(x)(y)\"\nWScript.Echo re.Replace(\"xy\", \"$2$1$3$0$\")\n", "2Trueb\nyx$3$0$" },
    // IgnoreCase of letters and of a class's range.
    new object[] { New + "re.Pattern = \"AB\"\nre.IgnoreCase = True\nWScript.Echo re.Test(\"xaby\") & re.Replace(\"aBc\", \"-\")\nre.Pattern = \"[a-c]+\"\nWScript.Echo re.Execute(\"xABCy\")(0)\n", "True-c\nABC" },
    // ^ and $ with and without MultiLine at a line feed.
    new object[] { New + "re.Pattern = \"^b\"\nre.MultiLine = True\nWScript.Echo re.Test(\"a\" & Chr(10) & \"b\")\nre.MultiLine = False\nWScript.Echo re.Test(\"a\" & Chr(10) & \"b\")\nre.Pattern = \"a$\"\nWScript.Echo re.Test(\"a\" & Chr(10)) & re.Test(\"ba\")\n", "-1\n0\nFalseTrue" },
    // A backreference, escapes, a bounded quantifier, lookahead, classes with shorthand sets.
    new object[] { New + "re.Pattern = \"(\\w)\\1\"\nWScript.Echo re.Execute(\"abccd\")(0)\nre.Pattern = \"\\x41B\\t\"\nWScript.Echo re.Test(\"AB\" & Chr(9))\nre.Pattern = \"a{2,3}\"\nre.Global = True\nWScript.Echo re.Replace(\"aaaaaaa\", \"-\")\nre.Pattern = \"\\d+(?=%)\"\nWScript.Echo re.Execute(\"5 10% 20\")(0)\nre.Pattern = \"q(?!u)\"\nWScript.Echo re.Execute(\"quit qat\")(0).FirstIndex\nre.Pattern = \"[\\d.]+\"\nWScript.Echo re.Execute(\"v1.25b\")(0)\nre.Pattern = \"\\D\\W\\S\"\nWScript.Echo re.Test(\"a b\") & re.Test(\"x!y\")\n",
      "cc\n-1\n--a\n10\n5\n1.25\nTrueTrue" },
    // Annex B: an octal escape where no group has the number, in a class too; \x and \u without their digits, a { that starts no quantifier.
    new object[] { New + "re.Pattern = \"\\0a\\1x[\\2]\\101\"\nWScript.Echo re.Test(Chr(0) & \"a\" & Chr(1) & \"x\" & Chr(2) & \"A\") & re.Test(\"ax\")\nre.Pattern = \"\\cJ\\x4\\u12g{,2}a{x\"\nWScript.Echo re.Test(Chr(10) & \"x4u12g{,2}a{x\")\n", "TrueFalse\n-1" }
  ];

  /// <summary>A function's value called with arguments is called by its default member; a property of the script's that takes none raises 450, as Wine's cscript shows.</summary>
  [Test]
  public void AValueCalledWithArguments_IsCalledByItsDefaultMember() {
    const string Classes = "Class P\n  Public Default Property Get Item(i)\n    Item = i * 2\n  End Property\nEnd Class\nClass Q\n  Public Property Get Prop()\n    Set Prop = New P\n  End Property\nEnd Class\nFunction Make()\n  Set Make = New P\nEnd Function\nDim holder\nSet holder = New Q\n";
    var result = VBScriptFrontend.Import("t.vbs", Classes + "WScript.Echo Make()(3) & \" \" & holder.Prop()(4)\nOn Error Resume Next\nx = holder.Prop(5)\nWScript.Echo Err.Number\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "6 8", "450" }));
  }

  /// <summary>The script and the lines Microsoft's cscript echoes, where Wine's differs or fails.</summary>
  private static readonly object[] _windows = [
    // \8 names no group and is the digit, as ECMAScript's Annex B reads it; Wine reads a backslash and the digit.
    new object[] { New + "re.Pattern = \"a\\8\"\nWScript.Echo re.Test(\"a8\") & re.Test(\"a\\8\")\n", "TrueFalse" },
    // A pattern outside the syntax raises Microsoft's error: 5020 for a group not closed, 5018 for a
    // quantifier with nothing to repeat, 5019 for a class not closed, 5017 for the rest; Wine raises E_FAIL.
    new object[] { New + "re.Pattern = \"a(b\"\nOn Error Resume Next\nx = re.Test(\"ab\")\nWScript.Echo Err.Number\nErr.Clear\nre.Pattern = \"*a\"\nx = re.Test(\"a\")\nWScript.Echo Err.Number\nErr.Clear\nre.Pattern = \"[a\"\nx = re.Execute(\"a\").Count\nWScript.Echo Err.Number\nErr.Clear\nre.Pattern = \"(?<=a)b\"\nx = re.Replace(\"ab\", \"\")\nWScript.Echo Err.Number\n", "5020\n5018\n5019\n5017" },
    // A group inside a repetition keeps its capture of an earlier repetition; Wine forgets it, as ECMAScript does.
    new object[] { New + "re.Pattern = \"(?:(a)|b)+\"\nSet ms = re.Execute(\"ab\")\nWScript.Echo ms.Count & \"|\" & ms(0) & \"|\" & ms(0).SubMatches(0) & TypeName(ms(0).SubMatches(0))\nre.Pattern = \"((a)|b)+\"\nSet ms = re.Execute(\"ab\")\nWScript.Echo ms(0).SubMatches(0) & ms(0).SubMatches(1)\nre.Pattern = \"(a)|b\"\nWScript.Echo TypeName(re.Execute(\"b\")(0).SubMatches(0))\n", "1|ab|aString\nba\nEmpty" },
    // \c before a character that is no letter is no "\c" and the character, nor is \c at the end; Wine reads the backslash and the letter.
    new object[] { New + "re.Pattern = \"\\c1\"\nWScript.Echo re.Test(\"\\c1\")\nre.Pattern = \"\\c\"\nWScript.Echo re.Test(\"\\c\")\nre.Pattern = \"\\c\\cJ\"\nWScript.Echo re.Test(\"\\c\" & Chr(10))\nre.Pattern = \"\\cJ\"\nWScript.Echo re.Test(Chr(10))\n", "0\n0\n0\n-1" },
    // An empty match under Global moves on by one character; Wine loops.
    new object[] { New + "re.Pattern = \"a*\"\nre.Global = True\nWScript.Echo re.Replace(\"baaac\", \"-\") & \" \" & re.Execute(\"baa\").Count\n", "-b--c- 3" },
    // For Each over the groups of a match, and TypeName of the collection, the match and the groups.
    new object[] { New + "re.Pattern = \"(a)(b)?\"\nSet ms = re.Execute(\"a\")\nFor Each s In ms(0).SubMatches\n  WScript.Echo \"[\" & s & \"]\"\nNext\nWScript.Echo TypeName(ms) & \" \" & TypeName(ms(0)) & \" \" & TypeName(ms(0).SubMatches)\n", "[a]\n[]\nIMatchCollection2 IMatch2 ISubMatches" },
    // . leaves out the line feed alone and \s is [ \f\n\r\t\v], as Microsoft documents them; Wine follows ECMAScript.
    new object[] { New + "re.Pattern = \"a.b\"\nWScript.Echo re.Test(\"a\" & Chr(13) & \"b\") & re.Test(\"a\" & Chr(10) & \"b\")\nre.Pattern = \"\\s\"\nWScript.Echo re.Test(ChrW(160)) & re.Test(Chr(11))\n", "TrueFalse\nFalseTrue" }
  ];

  private static IEnumerable<object[]> All => _scripts.Concat(_windows).Cast<object[]>();

  [TestCaseSource(nameof(All))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatWinesCScriptPrints(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-regexp"), Is.EqualTo((0, expected)));

  [TestCaseSource(nameof(_windows))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints_OnWindows(string script, string expected) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript differs here; Microsoft's cscript on Windows is the reference.");
    Assert.That(CScriptHost.Lines(script, "vbs-regexp"), Is.EqualTo((0, expected)));
  }

  /// <summary>A function of the script and the text it gives, which C# and node give alike: Wine's cscript gives it too.</summary>
  private static readonly object[] _functions = [
    // A group inside a repetition that the last repetition sets, a match from a start past 0, the default members.
    new object[] { "Set re = New RegExp\n  re.Pattern = \"(?:(a)|b)+\"\n  Set m = re.Execute(\"xba\")(0)\n  F = m.FirstIndex & \"|\" & m & \"|\" & m.SubMatches(0)", "1|ba|a" },
    // A backreference to a group without a match matches the empty string; Global, IgnoreCase, MultiLine.
    new object[] { "Set re = New RegExp\n  re.Pattern = \"(a)?b\\1c\"\n  F = re.Test(\"bc\")\n  re.Pattern = \"^[a-c]\\w*$\"\n  re.Global = True\n  re.IgnoreCase = True\n  re.MultiLine = True\n  F = F & re.Replace(\"Ab\" & Chr(10) & \"zz\" & Chr(10) & \"c1\", \"<$&>\")", "True<Ab>\nzz\n<c1>" },
    // Lookahead, \b, a bounded repetition of a group, $` and $'.
    new object[] { "Set re = New RegExp\n  re.Pattern = \"\\b(\\w)(\\w){1,2}(?=\\s)\"\n  re.Global = True\n  F = re.Replace(\"ab cde fghi j \", \"[$1$2]\") & \"|\"\n  re.Pattern = \"d\"\n  re.Global = False\n  F = F & re.Replace(\"cde\", \"$'$`\")", "[ab] [ce] fghi j |cece" }
  ];

  private static IrModule Function(string body) {
    var result = VBScriptFrontend.Import("t.vbs", "Function F()\n  " + body + "\nEnd Function\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  [TestCaseSource(nameof(_functions))]
  public void TheFunction_GivesTheText_InTheInterpreter(string body, string expected)
    => Assert.That(IrInterpreter.Instantiate(Function(body)).Call("F") is IrVariant variant ? variant.Value : null, Is.EqualTo(expected));

  [TestCaseSource(nameof(_functions))]
  [Category("EndToEnd")]
  public void TheFunction_GivesTheText_InCSharp(string body, string expected) {
    var module = CSharpEmitter.Legalize(Function(body), () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    var text = CSharpEmitter.Emit(module)[0].Content;
    var build = Directory.CreateTempSubdirectory("polypiler-regexp-").FullName;
    try {
      var program = HostFilesEndToEndTests.BuildProgram(text + "\npublic static class PolypilerEntry { public static void Main() { System.Console.Write(t.F()); } }\n", build);
      Assert.That(Start("dotnet", program, build), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  [TestCaseSource(nameof(_functions))]
  [Category("EndToEnd")]
  public void TheFunction_GivesTheText_OnNode(string body, string expected) {
    var profile = JavaScriptProfile.Default;
    var text = JavaScriptEmitter.Emit(JavaScriptEmitter.Legalize(Function(body), () => PrecomputedImplementations.Module, profile, FloatMode.Accurate), profile).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-regexp-").FullName;
    try {
      File.WriteAllText(Path.Combine(build, "t" + profile.Extension), text);
      File.WriteAllText(Path.Combine(build, "run.mjs"), "const m = await import(\"./t" + profile.Extension + "\");\nprocess.stdout.write(String(m.F()[1]));\n");
      Assert.That(Start("node", Path.Combine(build, "run.mjs"), build), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>
  /// A group inside a repetition that a later repetition leaves without a capture: the interpreter and C#
  /// keep the earlier one, as Microsoft's VBScript does; node, whose ECMAScript forgets it, throws rather
  /// than give another text.
  /// </summary>
  [Test]
  [Category("EndToEnd")]
  public void AGroupForgottenByEcmaScript_IsKeptInCSharp_AndThrowsOnNode() {
    const string body = "Set re = New RegExp\n  re.Pattern = \"(?:(a)|b)+\"\n  F = re.Execute(\"ab\")(0).SubMatches(0)";
    Assert.That(IrInterpreter.Instantiate(Function(body)).Call("F") is IrVariant variant ? variant.Value : null, Is.EqualTo("a"));
    TheFunction_GivesTheText_InCSharp(body, "a");
    var profile = JavaScriptProfile.Default;
    var text = JavaScriptEmitter.Emit(JavaScriptEmitter.Legalize(Function(body), () => PrecomputedImplementations.Module, profile, FloatMode.Accurate), profile).Single().Content;
    var build = Directory.CreateTempSubdirectory("polypiler-regexp-").FullName;
    try {
      File.WriteAllText(Path.Combine(build, "t" + profile.Extension), text);
      File.WriteAllText(Path.Combine(build, "run.mjs"), "const m = await import(\"./t" + profile.Extension + "\");\nm.F();\n");
      var start = new ProcessStartInfo("node", [Path.Combine(build, "run.mjs")]) { WorkingDirectory = build, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.Not.EqualTo((0, "")));
      Assert.That(error.Result, Does.Contain("inside a repetition has no capture"));
    } finally {
      Directory.Delete(build, true);
    }
  }

  /// <summary>Below ECMAScript 2022 the start of each group has no form - the flag d - and the capability table refuses it.</summary>
  [Test]
  public void BelowEcmaScript2022_TheMatchIsRefused() {
    var profile = JavaScriptProfile.Parse("es2020");
    var legalized = JavaScriptEmitter.Legalize(Function("Set re = New RegExp\n  F = re.Test(\"a\")"), () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(JavaScriptEmitter.Check(legalized, profile).Select(problem => problem.ToString()), Has.Some.Contains("'RegexExec' cannot be expressed in JavaScript profile 'es2020'"));
  }

  /// <summary>A script that creates none carries no class of it; one with a class named RegExp keeps it for New, and CreateObject takes the other.</summary>
  [Test]
  public void TheClasses_AreAddedWhereTheScriptCreatesOne() {
    Assert.That(VBScriptFrontend.Import("t.vbs", "WScript.Echo 1\n").Module!.Types.OfType<IrClassType>(), Is.Empty);
    var result = VBScriptFrontend.Import("t.vbs", "Class RegExp\n  Public Pattern\nEnd Class\nSet a = New RegExp\nSet b = CreateObject(\"VBScript.RegExp\")\nb.Pattern = \"x\"\nWScript.Echo TypeName(a) & \" \" & TypeName(b) & \" \" & b.Test(\"axb\")\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "RegExp IRegExp2 True" }));
  }

  /// <summary>PlyIrRegexExec is a function of the expression's class alone; elsewhere it is no built-in.</summary>
  [Test]
  public void ThePrimitive_IsNoBuiltinOutsideTheClass() {
    var result = VBScriptFrontend.Import("t.vbs", "Set re = New RegExp\nx = PlyIrRegexExec(\"a\", \"a\", 0)\n");
    Assert.That(result.Diagnostics, Is.Not.Empty);
  }

  private static string Start(string program, string argument, string directory) {
    var start = new ProcessStartInfo(program, [argument]) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")));
    return output;
  }

}
