using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// O0063 (#780): the frontend resolves the protocols of the data model statically. It is required, so it
/// runs at every level; <c>--disable-opt O0063</c> switches it off, and then the first protocol operation
/// is refused with PLY1824, which names the operation, its special method and the switch.
/// </summary>
[TestFixture]
public sealed class PythonProtocolResolutionTests {

  private static readonly PythonImportOptions Off = new() { ResolveProtocols = false };

  private const string Point = "class P:\n    def __init__(self, x: int) -> None:\n        self.x = x\n\n";

  private static readonly (string Name, string Source, string Operation, string Method)[] Operations = [
    ("Index", "def f(n: int) -> int:\n    a = [n, 2]\n    return a[0]\n", "a[0]", "__getitem__"),
    ("Slice", "def f(n: int) -> int:\n    a = [n, 2]\n    b = a[1:]\n    return 0\n", "a[1:]", "__getitem__"),
    ("TupleIndex", "def f(n: int) -> int:\n    t = (n, 2)\n    return t[1]\n", "t[1]", "__getitem__"),
    ("Store", "def f(n: int) -> int:\n    a = [n, 2]\n    a[0] = 3\n    return 0\n", "a[0]", "__setitem__"),
    ("Len", "def f(n: int) -> int:\n    a = [n, 2]\n    return len(a)\n", "len(a)", "__len__"),
    ("ForList", "def f(n: int) -> int:\n    a = [n, 2]\n    s = 0\n    for x in a:\n        s += x\n    return s\n", "a", "__iter__"),
    ("ForRange", "def f(n: int) -> int:\n    s = 0\n    for i in range(n):\n        s += i\n    return s\n", "range(n)", "__iter__"),
    ("Comprehension", "def f(n: int) -> int:\n    b = [x for x in (n, 2)]\n    return 0\n", "(n, 2)", "__iter__"),
    ("Builtin", "def f(n: int) -> int:\n    return sum(range(n))\n", "range(n)", "__iter__"),
    ("Membership", "def f(n: int) -> bool:\n    return n in [1, 2]\n", "n in [1, 2]", "__contains__"),
    ("AttributeStore", Point + "def f(n: int) -> int:\n    return 0\n", "self.x", "__setattr__")
  ];

  private static IEnumerable<TestCaseData> Refused()
    => Operations.Select(item => new TestCaseData(item.Source, item.Operation, item.Method).SetName($"{nameof(AProtocolOperation_IsRefusedWhenTheResolutionIsOff)}({item.Name})"));

  private static IEnumerable<TestCaseData> Resolved()
    => Operations.Select(item => new TestCaseData(item.Source).SetName($"{nameof(AProtocolOperation_IsResolvedByDefault)}({item.Name})"));

  [TestCaseSource(nameof(Refused))]
  public void AProtocolOperation_IsRefusedWhenTheResolutionIsOff(string source, string operation, string method)
    => Assert.That(PythonSnippet.Refusals(source, Off), Has.Some.Contains($"error PLY1824: the protocol operation '{operation}' ({method}) is not resolved: --disable-opt O0063 switches off its static resolution, and the Python frontend has no dynamic form of it"));

  [TestCaseSource(nameof(Resolved))]
  public void AProtocolOperation_IsResolvedByDefault(string source)
    => Assert.That(PythonSnippet.Import(source).Diagnostics, Is.Empty);

  [Test]
  public void AnAttributeLoad_IsRefusedWhenTheResolutionIsOff() {
    var refusals = PythonSnippet.Refusals("class P:\n    x: int = 1\n\ndef f(n: int) -> int:\n    return P().x\n", Off);
    Assert.That(refusals, Has.Some.Contains("PLY1824: the protocol operation 'P().x' (__getattribute__)"));
  }

  [Test]
  public void ACodeWithoutAProtocolOperation_ImportsWhenTheResolutionIsOff()
    => Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n    return n * 2 + 1\n", "f", 20L), Is.EqualTo("int 41"));

  [Test]
  public void ConstantsOfAModuleAndAClass_AreNoProtocolOperations() {
    var source = "import math\n\nclass C:\n    K = 3\n\ndef f(n: int) -> float:\n    return math.pi * C.K + n\n";
    Assert.That(PythonSnippet.Import(source, Off).Diagnostics, Is.Empty);
  }

  [Test]
  public void TheResolution_IsRegisteredAsARequiredSpecialization() {
    Assert.That(PassRegistry.Core.Find(PyProtocolResolution.Id), Is.EqualTo(new PassEntry("O0063", "Python protocol resolution", PassStage.Specialize, PassKind.Required)));
    Assert.That(PassRegistry.Core.Runs("O0063", OptimizationLevel.None, new HashSet<string>()), Is.True);
    Assert.That(PassRegistry.Core.Runs("O0063", OptimizationLevel.Default, new HashSet<string> { "O0063" }), Is.False);
  }

  [TestCase("")]
  [TestCase("--opt none")]
  [TestCase("--disable-opt O0062")]
  public void Translate_ResolvesTheProtocols(string options) {
    var (exitCode, error) = Translate("javascript", options);
    Assert.That((exitCode, error), Is.EqualTo(((int)ExitCode.Success, "")));
  }

  [TestCase("javascript", "--disable-opt O0063")]
  [TestCase("javascript", "--opt none --disable-opt O0063")]
  [TestCase("csharp", "--disable-opt O0100,O0063")]
  [TestCase("python", "--opt none --disable-opt O0063")]
  public void Translate_WithTheResolutionOff_RefusesEveryTarget(string target, string options) {
    var (exitCode, error) = Translate(target, options);
    Assert.That(exitCode, Is.EqualTo((int)ExitCode.UnsupportedConstruct));
    Assert.That(error, Does.Contain("error PLY1824: the protocol operation 'len(a)' (__len__) is not resolved: --disable-opt O0063"));
  }

  private static (int ExitCode, string Error) Translate(string target, string options) {
    var directory = Directory.CreateTempSubdirectory("polypiler-o0063-").FullName;
    try {
      var source = Path.Combine(directory, "protocols.py");
      File.WriteAllText(source, "def f(n: int) -> int:\n    a = [n, 2]\n    return len(a)\n");
      using var output = new StringWriter();
      using var error = new StringWriter();
      var exitCode = Program.Run(["translate", source, "--from", "python", "--to", target, "--output", Path.Combine(directory, "out"), .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)], output, error);
      return (exitCode, error.ToString());
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
