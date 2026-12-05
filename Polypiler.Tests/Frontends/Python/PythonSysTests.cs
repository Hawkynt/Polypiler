using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>sys</c> and <c>print()</c> on the host process (#1740) case by case: every form of <c>print</c>, the
/// streams' <c>write</c> and <c>flush</c>, <c>SystemExit</c> of each code and under each handler,
/// <c>sys.argv</c>, <c>sys.maxsize</c>, <c>sys.version_info</c> and <c>str()</c> of an optional value,
/// and each use the import refuses. Every expected value is CPython 3.14's: the outcome of <c>f(n)</c>
/// and what it wrote to each stream; the fixture <c>tests/fixtures/python/sys</c> holds the rest.
/// </summary>
[TestFixture]
public sealed class PythonSysTests {

  private const string Header = "import os\nimport sys\nfrom sys import argv, exit, stderr, stdout, version_info\n\n\n";

  // Generated from CPython 3.14.10: each f(n) run in a fresh directory as python -c, whose sys.argv is ['-c'].
  private static readonly object[] _cases = [
    new object[] { "def f(n: int) -> str:\n    print()\n    print(None)\n    print(n, 2.5, True, \"s\")\n    print(\"a\", \"b\", sep=\"\")\n    print(\"a\", end=\"\")\n    print(\"x\", sep=None, end=None)\n    print(\"e\", file=sys.stderr)\n    print(\"o\", file=sys.stdout, flush=True)\n    print(\"n\", file=None, flush=False)\n    print(\"m\", flush=None)\n    return \"done\"\n", 3L, "str 'done'", "\nNone\n3 2.5 True s\nab\nax\no\nn\nm\n", "e\n" },
    new object[] { "def f(n: int) -> str:\n    s = \"-\" * n\n    print(\"a\", \"b\", \"c\", sep=s)\n    print(\"a\", \"b\", sep=str(n), end=str(n))\n    return \"done\"\n", 2L, "str 'done'", "a--b--c\na2b2", "" },
    new object[] { "def f(n: int) -> str:\n    words = [\"x\", \"y\"]\n    print(*words, sep=\",\")\n    empty: list[str] = []\n    print(*empty)\n    print(ValueError(\"v\"), KeyError(\"k\"))\n    return \"done\"\n", 0L, "str 'done'", "x,y\n\nv 'k'\n", "" },
    new object[] { "def g() -> None:\n    return print(\"r\", end=\"!\")\n\ndef h() -> None:\n    return sys.stderr.flush()\n\ndef f(n: int) -> str:\n    g()\n    h()\n    return \"done\"\n", 0L, "str 'done'", "r!", "" },
    new object[] { "def f(n: int) -> str:\n    with open(\"p\", \"w\") as o:\n        print(\"a\", n, file=o)\n        print(\"b\", file=o, end=\"\")\n    with open(\"p\") as i:\n        text = i.read()\n    os.remove(\"p\")\n    return text\n", 4L, "str 'a 4\\nb'", "", "" },
    new object[] { "def f(n: int) -> str:\n    a = sys.stdout.write(\"h\\u00e9llo\\n\")\n    b = sys.stderr.write(\"err\")\n    sys.stdout.flush()\n    sys.stderr.flush()\n    return str(a) + \" \" + str(b)\n", 0L, "str '6 3'", "héllo\n", "err" },
    new object[] { "def f(n: int) -> str:\n    stdout.write(\"from\\n\")\n    stderr.write(\"import\\n\")\n    return \"done\"\n", 0L, "str 'done'", "from\n", "import\n" },
    new object[] { "def f(n: int) -> str:\n    try:\n        sys.exit()\n    except SystemExit as e:\n        return \"[\" + str(e) + \"] \" + str(e.code)\n    return \"none\"\n", 0L, "str '[] None'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        sys.exit(None)\n    except SystemExit as e:\n        return \"[\" + str(e) + \"] \" + str(e.code)\n    return \"none\"\n", 0L, "str '[] None'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        sys.exit(n)\n    except SystemExit as e:\n        return \"[\" + str(e) + \"] \" + str(e.code)\n    return \"none\"\n", 3L, "str '[3] 3'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        sys.exit(n > 1)\n    except SystemExit as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 3L, "str '[True]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        sys.exit(\"bad \" + str(n))\n    except SystemExit as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 3L, "str '[bad 3]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    c = n if n > 0 else None\n    try:\n        sys.exit(c)\n    except SystemExit as e:\n        return \"[\" + str(e) + \"] \" + str(e.code)\n    return \"none\"\n", 0L, "str '[] None'", "", "" },
    new object[] { "def f(n: int) -> str:\n    c = n if n > 0 else None\n    try:\n        sys.exit(c)\n    except SystemExit as e:\n        return \"[\" + str(e) + \"] \" + str(e.code)\n    return \"none\"\n", 6L, "str '[6] 6'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        raise SystemExit\n    except BaseException as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 0L, "str '[]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        raise SystemExit(n)\n    except (ValueError, SystemExit) as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 4L, "str '[4]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        raise SystemExit(n)\n    except (SystemExit, ValueError) as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 5L, "str '[5]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        raise ValueError(\"v\" + str(n))\n    except (KeyError, SystemExit, ValueError) as e:\n        return \"[\" + str(e) + \"]\"\n    return \"none\"\n", 3L, "str '[v3]'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        exit(n)\n    except:\n        return \"bare\"\n    return \"none\"\n", 1L, "str 'bare'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        try:\n            sys.exit(n)\n        except Exception:\n            return \"exception\"\n        except SystemExit:\n            return \"second\"\n    except SystemExit:\n        return \"outer\"\n    return \"none\"\n", 1L, "str 'second'", "", "" },
    new object[] { "def f(n: int) -> str:\n    try:\n        if n > 0:\n            raise ValueError(\"v\")\n        sys.exit(n)\n    except Exception as e:\n        return \"exception \" + str(e)\n    return \"none\"\n", 1L, "str 'exception v'", "", "" },
    new object[] { "def f(n: int) -> str:\n    sys.exit(n)\n    return \"none\"\n", 3L, "raise SystemExit", "", "" },
    new object[] { "def g(e: SystemExit) -> str:\n    return str(e.code)\n\ndef f(n: int) -> str:\n    try:\n        sys.exit(n)\n    except SystemExit as e:\n        return g(e)\n    return \"none\"\n", 5L, "str '5'", "", "" },
    new object[] { "def f(n: int) -> str:\n    c = n if n > 0 else None\n    a = SystemExit(None)\n    b = SystemExit(c)\n    return \"[\" + str(a) + \"] [\" + str(b) + \"] \" + str(b.code)\n", 0L, "str '[None] [None] None'", "", "" },
    new object[] { "def f(n: int) -> str:\n    sys.argv.append(\"x\")\n    return str(len(sys.argv)) + \" \" + str(len(argv)) + \" \" + argv[1]\n", 0L, "str '2 2 x'", "", "" },
    new object[] { "def f(n: int) -> str:\n    return str(sys.maxsize) + \" \" + str(sys.maxsize + n)\n", 1L, "str '9223372036854775807 9223372036854775808'", "", "" },
    new object[] { "def f(n: int) -> str:\n    v = sys.version_info\n    return str(v[0]) + str(sys.version_info >= (3, 8)) + str(sys.version_info < (3,)) + str((3, 14) < sys.version_info) + str(version_info > (3, 7, 9)) + str(sys.version_info <= (4,)) + str(sys.version_info != (2, 7)) + str(sys.version_info == (3,))\n", 0L, "str '3TrueFalseTrueTrueTrueTrueFalse'", "", "" },
    new object[] { "def f(n: int) -> str:\n    a = n if n > 0 else None\n    b = 1.5 if n > 0 else None\n    c = n > 1 if n > 0 else None\n    d = \"s\" if n > 0 else None\n    return str(a) + \" \" + str(b) + \" \" + str(c) + \" \" + str(d)\n", 0L, "str 'None None None None'", "", "" },
    new object[] { "def f(n: int) -> str:\n    a = n if n > 0 else None\n    b = 1.5 if n > 0 else None\n    c = n > 1 if n > 0 else None\n    d = \"s\" if n > 0 else None\n    return str(a) + \" \" + str(b) + \" \" + str(c) + \" \" + str(d)\n", 2L, "str '2 1.5 True s'", "", "" }
  ];

  /// <summary>A call against a fixed host without arguments: its outcome and what it wrote to each stream.</summary>
  private static (string Outcome, string Output, string Error) Run(string source, long n, IReadOnlyList<string>? arguments = null) {
    var host = new FixedHost(arguments ?? [], new Dictionary<string, string>());
    string outcome;
    try {
      var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(Header + source), host);
      outcome = PythonOutcome.ShowPython(instance.Call("f", new System.Numerics.BigInteger(n)));
    } catch (IrException exception) {
      outcome = "raise " + PythonOutcome.Exception(exception.Class.Name);
    }

    return (outcome, host.Output, host.Error);
  }

  [TestCaseSource(nameof(_cases))]
  public void TheImport_DoesWhatCPythonDid(string source, long n, string outcome, string output, string error)
    => Assert.That(Run(source, n), Is.EqualTo((outcome, output, error)));

  /// <summary>The arguments of the host follow the program's name, each kept whole.</summary>
  [Test]
  public void TheArguments_FollowTheProgramsName() {
    const string source = "def f(n: int) -> str:\n    return \"|\".join(sys.argv)\n";
    Assert.That(Run(source, 0, ["a b", "gr\u00fc\u00dfe", ""]).Outcome, Is.EqualTo("str 'snippet.py|a b|gr\u00fc\u00dfe|'"));
    Assert.That(Run(source, 0).Outcome, Is.EqualTo("str 'snippet.py'"));
  }

  [TestCase("def f(n: int) -> int:\n    return len(sys.path)\n", "error PLY1833: 'sys.path' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> int:\n    return len(sys.modules)\n", "error PLY1833: 'sys.modules' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return sys._getframe().f_code.co_name\n", "error PLY1833: 'sys._getframe' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return sys.stdin.read()\n", "error PLY1833: 'sys.stdin' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return sys.version\n", "error PLY1833: 'sys.version' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> None:\n    sys.exit(1, 2)\n", "error PLY1802: 'sys.exit(1, 2), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    sys.exit(code=1)\n", "error PLY1833: 'sys.exit' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> None:\n    sys.exit(1.5)\n", "error PLY1802: 'SystemExit of a value of the type float' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    return sys.stdout.write(n)\n", "error PLY1802: 'sys.stdout.write of a int, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    return sys.stdout.write()\n", "error PLY1802: 'sys.stdout.write(), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    sys.stderr.flush(n)\n", "error PLY1802: 'sys.stderr.flush(n), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    sys.stdout.close()\n", "error PLY1833: 'sys.stdout.close' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> None:\n    s = sys.stdout\n", "error PLY1801")]
  [TestCase("def f(n: int) -> None:\n    print(*[\"a\"], \"b\")\n", "error PLY1802: 'print(*[\"a\"], \"b\"): a starred argument is a list of str, and alone' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(*[n])\n", "error PLY1802: 'print(*[n]): a starred argument is a list of str, and alone' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(\"a\", sep=n)\n", "error PLY1802: 'print() of a int as sep or end, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(\"a\", file=n)\n", "error PLY1802: 'print() to a int' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    with open(\"b\", \"wb\") as o:\n        print(\"a\", file=o)\n", "error PLY1802: 'print() to a BufferedIOBase' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(\"a\", flush=n > 0)\n", "error PLY1802: 'print(\"a\", flush=n > 0), whose keyword flush print() does not take,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(\"a\", fill=1)\n", "error PLY1802: 'print(\"a\", fill=1), whose keyword fill print() does not take,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    print(\"a\", **{\"sep\": \"\"})\n", "error PLY1830")]
  [TestCase("def f(n: int) -> None:\n    e = SystemExit(1, 2)\n    raise e\n", "error PLY1843: exception construct 'a SystemExit made with other arguments than its code: SystemExit(1, 2)' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> bool:\n    return sys.version_info >= (n, 0)\n", "error PLY1820: sequence operation '>= of the types tuple[int, int, int] and tuple[int, int]'")]
  [TestCase("def f(n: int) -> bool:\n    return sys.version_info is (3, 0)\n", "error PLY18")]
  [TestCase("def f(n: int) -> str:\n    try:\n        return [\"a\"][n]\n    except LookupError as e:\n        return str(e)\n", "error PLY1802: 'except LookupError as e, which also catches IndexError,' is not supported by the Python frontend")]
  public void Uses_OutsideTheSubset_AreRefused(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals(Header + source)), Does.Contain(named));

  /// <summary>A program that cannot raise <c>SystemExit</c> keeps <c>except Exception</c> one clause of the class.</summary>
  [Test]
  public void WithoutSys_ExceptException_IsOneClause() {
    var module = PythonSnippet.Module("def f(n: int) -> int:\n    try:\n        return 1 // n\n    except Exception:\n        return 0\n");
    var catches = module.Functions.SelectMany(function => PythonSnippet.Statements(function.Body)).OfType<IrTry>().SelectMany(attempt => attempt.Catches).ToList();
    Assert.That(catches.Select(clause => clause.Class), Is.EqualTo(new[] { IrExceptionClass.Exception }));
    Assert.That(catches.SelectMany(clause => PythonSnippet.Statements(clause.Body)).SelectMany(IrTree.Nodes).OfType<IrTypeTest>(), Is.Empty);
  }

}
