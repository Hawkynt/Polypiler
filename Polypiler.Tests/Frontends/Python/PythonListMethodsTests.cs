using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The list methods of #1831 case by case: the messages of the exceptions they raise, a bool as a
/// position and as the value looked for, an int looked for in a list of floats, a list held in a list
/// sorted in place, a key that is a function of the import, and every call the import refuses. Every
/// value is the one CPython 3.14 gives; the fixture <c>tests/fixtures/python/listmethods</c> holds the
/// positions and the orders.
/// </summary>
[TestFixture]
public sealed class PythonListMethodsTests {

  private const string Prelude = "def neg(x: int) -> int:\n    return -x\n\n";

  [TestCase("try:\n        return str([1, 2].index(n))\n    except ValueError as e:\n        return str(e)", 5L, "str 'list.index(x): x not in list'")]
  [TestCase("try:\n        return str([1, 2].index(n))\n    except ValueError as e:\n        return str(e)", 2L, "str '1'")]
  [TestCase("xs = [1, 2]\n    try:\n        xs.remove(n)\n    except ValueError as e:\n        return str(e)\n    return str(len(xs))", 5L, "str 'list.remove(x): x not in list'")]
  [TestCase("xs = [1, 2]\n    try:\n        xs.remove(n)\n    except ValueError as e:\n        return str(e)\n    return str(len(xs))", 1L, "str '1'")]
  [TestCase("xs: list[int] = []\n    try:\n        xs.pop(n)\n    except IndexError as e:\n        return str(e)\n    return ''", 0L, "str 'pop from empty list'")]
  [TestCase("xs = [1]\n    try:\n        return str(xs.pop(n))\n    except IndexError as e:\n        return str(e)", 1L, "str 'pop index out of range'")]
  [TestCase("xs = [1]\n    try:\n        return str(xs.pop(n))\n    except IndexError as e:\n        return str(e)", -1L, "str '1'")]
  [TestCase("xs = [1]\n    try:\n        return str(xs.pop(n))\n    except IndexError as e:\n        return str(e)", -2L, "str 'pop index out of range'")]
  [TestCase("xs = [1]\n    try:\n        return str(xs.pop(n))\n    except IndexError as e:\n        return str(e)", 0L, "str '1'")]
  [TestCase("xs = [10, 20, 30]\n    xs.insert(n > 0, 5)\n    return ','.join([str(x) for x in xs])", 1L, "str '10,5,20,30'")]
  [TestCase("xs = [10, 20, 30]\n    xs.insert(n > 0, 5)\n    return ','.join([str(x) for x in xs])", 0L, "str '5,10,20,30'")]
  [TestCase("return str([1, 0].index(n > 0)) + str([1, 1, 0].count(True))", 1L, "str '02'")]
  [TestCase("return str([1.5, 2.0].index(n)) + str([2.0, 2.0].count(n))", 2L, "str '12'")]
  [TestCase("rows = [[3, 1], [2, 0]]\n    rows[n % 2].sort()\n    return str(rows[0][0]) + str(rows[1][0])", 0L, "str '12'")]
  [TestCase("rows = [[3, 1], [2, 0]]\n    rows[n % 2].sort()\n    return str(rows[0][0]) + str(rows[1][0])", 1L, "str '30'")]
  [TestCase("xs = [1, 3, 2]\n    xs.sort(key=neg, reverse=n > 0)\n    return ','.join([str(x) for x in xs])", 0L, "str '3,2,1'")]
  [TestCase("xs = [1, 3, 2]\n    xs.sort(key=neg, reverse=n > 0)\n    return ','.join([str(x) for x in xs])", 1L, "str '1,2,3'")]
  [TestCase("xs = [2.5, -1.0, float(n)]\n    xs.sort()\n    return ','.join([str(x) for x in xs])", 0L, "str '-1.0,0.0,2.5'")]
  [TestCase("xs = [1, 2]\n    xs.clear()\n    xs.clear()\n    return str(len(xs))", 0L, "str '0'")]
  [TestCase("xs = [n]\n    xs.reverse()\n    ys: list[int] = []\n    ys.reverse()\n    return str(xs[0]) + str(len(ys))", 7L, "str '70'")]
  public void TheImport_DoesWhatCPythonDid(string body, long n, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module($"{Prelude}def f(n: int) -> str:\n    {body}\n"), new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));

  [TestCase("xs.sort(1)", "error PLY1820: sequence operation 'sort' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.sort(cmp=None)", "error PLY1820: sequence operation 'sort' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.index()", "error PLY1820: sequence operation 'index' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.index(1, 2, 3, 4)", "error PLY1820: sequence operation 'index' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.count(1, 2)", "error PLY1820: sequence operation 'count' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.reverse(1)", "error PLY1820: sequence operation 'reverse' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.insert(0, 1, 2)", "error PLY1820: sequence operation 'insert' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.remove(x=1)", "error PLY1820: sequence operation 'remove' with these arguments is not supported by the Python frontend")]
  [TestCase("xs.insert('a', 1)", "error PLY1820: sequence operation 'a position of the type str, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("xs.pop(1.5)", "error PLY1820: sequence operation 'a position of the type float, which raises TypeError,' is not supported by the Python frontend")]
  public void CallsCPythonRefuses_AreRefused(string call, string expected)
    => Assert.That(PythonSnippet.Refusals($"def f(n: int) -> int:\n    xs = [1, 2]\n    {call}\n    return 0\n"), Has.Some.Contains(expected));

}
