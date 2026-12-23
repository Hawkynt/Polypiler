using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2052: <c>hasattr</c> and <c>getattr</c> of a module by a constant name, answered as CPython 3.14
/// answers them in a script on linux, win32 and darwin. Where the answer depends on the platform it is the test of
/// the host's platform where the program runs. The linux values are what CPython 3.14.10 gives; those of
/// win32 and darwin are what typeshed's stubs state for 3.14.
/// </summary>
[TestFixture]
public sealed class PythonModuleAttributeTests {

  private const string Header = "import math\nimport os\nimport sys\nfrom os import path\n\n\n";

  private static readonly (string Name, string Source, string Linux, string Windows, string Darwin)[] Cases = [
    ("EveryPlatform", "def f() -> str:\n    return str(hasattr(os, 'path')) + str(hasattr(sys, 'platform')) + str(hasattr(path, 'exists'))\n",
      "TrueTrueTrue", "TrueTrueTrue", "TrueTrueTrue"),
    ("NoPlatform", "def f() -> str:\n    return str(hasattr(sys, '_mercurial')) + str(hasattr(math, 'nope'))\n", "FalseFalse", "FalseFalse", "FalseFalse"),
    ("OnlyInteractive", "def f() -> str:\n    return str(hasattr(sys, 'last_exc')) + str(hasattr(sys, 'ps1')) + getattr(sys, 'ps2', '-')\n", "FalseFalse-", "FalseFalse-", "FalseFalse-"),
    ("WindowsOnly", "def f() -> str:\n    return str(hasattr(os, 'O_BINARY')) + str(hasattr(sys, 'getwindowsversion'))\n", "FalseFalse", "TrueTrue", "FalseFalse"),
    ("PosixOnly", "def f() -> str:\n    return str(hasattr(os, 'getuid')) + str(hasattr(os, 'fork'))\n", "TrueTrue", "FalseFalse", "TrueTrue"),
    ("AsACondition", "def f() -> str:\n    if hasattr(os, 'getuid'):\n        return 'posix'\n    return 'other'\n", "posix", "other", "posix"),
    ("TheDefault", "def f() -> str:\n    return getattr(sys, '_mercurial', 'none')\n", "none", "none", "none"),
    ("TheAttribute", "def f() -> str:\n    return getattr(sys, 'platform', '?') + str(int(getattr(math, 'pi') * 100))\n", "linux314", "win32314", "darwin314")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Linux, item.Windows, item.Darwin).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_AnswersAsCPythonOnEachPlatform));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_AnswersAsCPythonOnTheHost));

  /// <summary>What <c>f()</c> gives against a host of a platform.</summary>
  private static string Run(IrModule module, string platform) {
    var instance = IrInterpreter.InstantiateHosted(module, new FixedHost([], new Dictionary<string, string>(), platform));
    return (string)instance.Call("f")!;
  }

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_AnswersAsCPythonOnEachPlatform(string source, string linux, string windows, string darwin) {
    var module = PythonSnippet.Module(Header + source);
    Assert.Multiple(() => {
      Assert.That(Run(module, "linux"), Is.EqualTo(linux), "linux");
      Assert.That(Run(module, "windows"), Is.EqualTo(windows), "windows");
      Assert.That(Run(module, "darwin"), Is.EqualTo(darwin), "darwin");
    });
  }

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_AnswersAsCPythonOnTheHost(string source, string linux, string windows, string darwin) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(Header + source)).Single().Content, false);
    var expected = OperatingSystem.IsWindows() ? windows : OperatingSystem.IsMacOS() ? darwin : linux;
    Assert.That(build.Method("f").Invoke(null, []), Is.EqualTo(expected));
  }

  [Test]
  public void AnAnswerOfEveryPlatform_IsAConstant()
    => Assert.That(PythonSnippet.Module(Header + Cases.Single(item => item.Name == "EveryPlatform").Source).Functions.Select(function => function.Name), Has.None.StartsWith("PySysPlatformIs"));

  [Test]
  public void AnAnswerOfSomePlatforms_TestsTheHostOnce()
    => Assert.That(PythonSnippet.Module(Header + Cases.Single(item => item.Name == "PosixOnly").Source).Functions.Select(function => function.Name), Has.One.EqualTo("PySysPlatformIs_linux_darwin"));

  /// <summary>A module of the import answers by what it binds, whatever the version of Python.</summary>
  [TestCase(14)]
  [TestCase(13)]
  public void AModuleOfTheImport_AnswersByWhatItBinds(int version) {
    var result = PythonFixture.Import("main.py",
      "import helper\n\n\ndef f() -> str:\n    return str(hasattr(helper, 'twice')) + str(hasattr(helper, 'Box')) + str(hasattr(helper, 'OFFSET')) + str(hasattr(helper, 'math'))"
      + " + str(hasattr(helper, 'nope')) + str(getattr(helper, 'OFFSET') + getattr(helper, 'LIMIT', 1))\n",
      new PythonImportOptions {
        Version = version,
        Modules = name => name == "helper" ? ("helper.py", "import math\n\nOFFSET = 100\n\n\ndef twice(x: int) -> int:\n    return x * 2\n\n\nclass Box:\n    pass\n") : null
      });
    Assert.That(PythonOutcome.Interpreted(PythonFixture.Module(result), new PythonCall("f", [])), Is.EqualTo("str 'TrueTrueTrueTrueFalse101'").Or.EqualTo("String TrueTrueTrueTrueFalse101"));
  }

  [TestCase("hasattr(sys, 'gettotalrefcount')", "which CPython answers by how it was built or run")]
  [TestCase("hasattr(os, '__file__')", "which CPython answers by how it was built or run")]
  [TestCase("getattr(os, 'O_BINARY', 0)", "of an attribute only some platforms have")]
  [TestCase("getattr(sys, '_mercurial')", "which raises AttributeError")]
  [TestCase("getattr(sys, '_mercurial', str(1))", "which is no constant")]
  [TestCase("hasattr(1, 'real')", "is created dynamically")]
  [TestCase("hasattr(sys, 'platform'[0:])", "is created dynamically")]
  [TestCase("hasattr(sys)", "is created dynamically")]
  [TestCase("hasattr(sys, 'platform', 1)", "is created dynamically")]
  [TestCase("getattr(sys, 'platform', 1, 2)", "is created dynamically")]
  [TestCase("hasattr(sys, name='platform')", "is created dynamically")]
  [TestCase("hasattr(pi, 'real')", "is created dynamically")]
  public void BeyondTheSubset_IsRefused(string call, string named)
    => Assert.That(PythonSnippet.Refusals("import os\nimport sys\nfrom math import pi\n\n\ndef f() -> bool:\n    return bool(" + call + ")\n"),
      Has.Some.Contains(named).And.None.Contains("PLY0001"));

  [Test]
  public void AModuleOfTheStandardLibraryForAnotherVersion_IsRefused()
    => Assert.That(PythonSnippet.Refusals("import sys\n\n\ndef f() -> bool:\n    return hasattr(sys, 'platform')\n", new PythonImportOptions { Version = 13 }),
      Has.Some.Contains("for Python 3.13, whose modules are known as those of 3.14"));

  /// <summary>A submodule bound by <c>from pkg import sub</c> answers as the module it is.</summary>
  [Test]
  public void ASubmoduleOfTheImport_AnswersByWhatItBinds()
    => Assert.That(PythonOutcome.Interpreted(PythonFixture.Module(PythonFixture.Import("main.py",
      "from pkg import sub\n\n\ndef f() -> str:\n    return str(hasattr(sub, 'x')) + str(hasattr(sub, 'X'))\n", new PythonImportOptions {
        Modules = name => name switch {
          "pkg" => ("pkg/__init__.py", "X = 1\n"),
          "pkg.sub" => ("pkg/sub.py", "x = 1\n"),
          _ => null
        }
      })), new PythonCall("f", [])), Does.EndWith("TrueFalse'").Or.EndWith("TrueFalse"));

  /// <summary>A function or class a module of the import binds is no module.</summary>
  [Test]
  public void ANameFromAModuleOfTheImport_IsRefused()
    => Assert.That(PythonFixture.Import("main.py", "from helper import twice\n\n\ndef f() -> bool:\n    return hasattr(twice, 'x')\n", new PythonImportOptions {
      Modules = name => name == "helper" ? ("helper.py", "def twice(x: int) -> int:\n    return x * 2\n") : null
    }).Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("is created dynamically"));

}
