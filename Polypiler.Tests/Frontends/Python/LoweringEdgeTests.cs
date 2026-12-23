using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The edges of the import beside the scenarios: conversions between the number types, temporaries
/// that keep the order of evaluation, the loop and match forms that need a flag or a fresh name,
/// unreachable code, names the module takes from the helpers, and an interpreter that does not parse.
/// Every value is CPython's.
/// </summary>
[TestFixture]
public sealed class LoweringEdgeTests {

  /// <summary>A bool stored into an int or a float variable, constant or not, is converted; a bool operand of arithmetic counts as 0 or 1.</summary>
  [TestCase(true, "float 11.0")]
  [TestCase(false, "float 6.5")]
  public void BoolStoredAsANumber_IsConverted(bool c, string expected) {
    const string source = "def f(c: bool) -> float:\n    x = True\n    x = 2\n    y = 1.5\n    y = c\n    z = 0.5\n    z = False\n    w = 3\n    w = c\n"
      + "    return x + y + z + w + True * 2.5 + c * 2.5 + (True + 1)\n";
    Assert.That(PythonSnippet.Run(source, "f", c), Is.EqualTo(expected));
  }

  /// <summary>A left operand of 'or' that is no variable but raises nothing is kept in a temporary without a question of order.</summary>
  [TestCase(0.0, "float 2.0")]
  [TestCase(1.5, "float -1.5")]
  public void PureOperandUsedTwice_IsKept(double x, string expected)
    => Assert.That(PythonSnippet.Run("def f(x: float, y: float) -> float:\n    return -x or y\n", "f", x, 2.0), Is.EqualTo(expected));

  [TestCase(1.5, "bool True")]
  [TestCase(0.5, "bool False")]
  public void IntConstantComparedWithAFloat_ComparesAsTheFloat(double x, string expected)
    => Assert.That(PythonSnippet.Run("def f(x: float) -> bool:\n    return 1 < x\n", "f", x), Is.EqualTo(expected));

  /// <summary>The arguments of range that are neither constants nor stable variables are kept in temporaries named after their roles.</summary>
  [Test]
  public void RangeArguments_AreKeptByTheirRoles() {
    const string source = "def f(a: int, b: int, s: int) -> int:\n    c = 0\n    for i in range(a + 0, b * 1, s - 0):\n        c += i\n    return c\n";
    Assert.That(PythonSnippet.Run(source, "f", 0L, 10L, 3L), Is.EqualTo("int 18"));
    Assert.That(PythonSnippet.Module(source).Functions.Single().Locals.Select(local => local.Name), Is.SupersetOf(new[] { "start", "stop", "step" }));
  }

  /// <summary>A capture inside a loop keeps the loop variable a counter of its own; a literal case with a guard and a last capture with a guard fall through.</summary>
  [TestCase(5L, "int 107")]
  [TestCase(0L, "int 0")]
  public void CapturesAndGuards_InLoopsAndAtTheEnd(long n, string expected) {
    const string source = "def f(n: int) -> int:\n    s = 0\n    for i in range(n):\n        match i:\n            case 0:\n                s += 100\n            case k if k > 2:\n                s += k\n"
      + "    match s:\n        case 1 if n > 100:\n            return -1\n        case i if i > 1000:\n            return i\n    return s\n";
    Assert.That(PythonSnippet.Run(source, "f", n), Is.EqualTo(expected));
  }

  /// <summary>A result of an int on one path and a float on another is a float.</summary>
  [Test]
  public void ResultOfIntAndFloat_KeepsEachValuesType() {
    const string source = "def f(c: bool) -> float:\n    if c:\n        return 1\n    return 2.5\n";
    // CPython gives the int 1 for True: the result keeps each value's type, and nothing is widened (#2010).
    Assert.That(PythonSnippet.Run(source, "f", true), Is.EqualTo("int 1"));
    Assert.That(PythonSnippet.Run(source, "f", false), Is.EqualTo("float 2.5"));
    Assert.That(PythonSnippet.Import(source).Caveats.Select(caveat => caveat.Id), Does.Not.Contain(PythonFrontend.Widened));
  }

  [Test]
  public void BoolLocalAndBareAnnotation_Import()
    => Assert.That(PythonSnippet.Run("def f(a: int) -> bool:\n    flag = a > 0\n    y: int\n    return flag\n", "f", 1L), Is.EqualTo("bool True"));

  /// <summary>A break inside a match inside a loop with an else clause sets the flag.</summary>
  [TestCase(2L, "int -1")]
  [TestCase(5L, "int 3")]
  public void BreakInsideMatch_SkipsTheElse(long n, string expected) {
    const string source = "def f(n: int) -> int:\n    r = 0\n    for i in range(n):\n        match i:\n            case 3:\n                break\n        r += 1\n    else:\n        r = -1\n    return r\n";
    Assert.That(PythonSnippet.Run(source, "f", n), Is.EqualTo(expected));
  }

  /// <summary>Code after a return is never read for definite assignment; a constant range of a zero step raises.</summary>
  [Test]
  public void UnreachableCodeAndConstantZeroStep() {
    Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n    for i in range(3):\n        return i\n    return 0\n    x = 2\n", "f", 1L), Is.EqualTo("int 0"));
    Assert.That(PythonSnippet.Run("def f() -> int:\n    for i in range(1, 5, 0):\n        pass\n    return 0\n", "f"), Is.EqualTo("raise ValueError"));
    Assert.That(PythonSnippet.Run("def f() -> int:\n    c = 0\n    for i in range(+3):\n        c += 1\n    return c\n", "f"), Is.EqualTo("int 3"));
  }

  [Test]
  public void WhileOfATrueFloat_RunsUntilBreak()
    => Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n    while 1.0:\n        x = n\n        break\n    return x\n", "f", 4L), Is.EqualTo("int 4"));

  [TestCase(3L, "int 1")]
  [TestCase(0L, "int 0")]
  public void ElseBranchThatReturns_LeavesTheThenBranchesAssignments(long n, string expected)
    => Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n    if n:\n        x = 1\n    else:\n        return 0\n    return x\n", "f", n), Is.EqualTo(expected));

  /// <summary>Recursion through a unary operator and through 'or' is typed by the fixed point.</summary>
  [Test]
  public void RecursionThroughOperators_IsTyped() {
    const string source = "def f(n: int) -> int:\n    return -f(n - 1) if n > 0 else 0\n\ndef g(n: int) -> int:\n    if n > 0:\n        return g(n - 1) or n\n    return -n\n";
    Assert.That(PythonSnippet.Run(source, "f", 3L), Is.EqualTo("int 0"));
    Assert.That(PythonSnippet.Run(source, "g", 3L), Is.EqualTo("int 1"));
  }

  /// <summary>A function of the module named like a helper keeps its name; the helper takes another.</summary>
  [Test]
  public void FunctionNamedLikeAHelper_KeepsItsName() {
    var module = PythonSnippet.Module("def PyAbsInt(x: int) -> int:\n    return abs(x) + 1\n");
    Assert.That(module.Functions.Select(function => function.Name), Is.EqualTo(new[] { "PyAbsInt", "PyAbsInt_1" }));
    Assert.That(PythonOutcome.Interpreted(module, new PythonCall("PyAbsInt", [-3L])), Is.EqualTo("int 4"));
  }

  /// <summary>An integer literal below 64 bits is exact as one above them; a multi-line construct is quoted by its first line.</summary>
  [Test]
  public void NegativeHugeLiteral_IsExact_AndMultiLineConstruct_IsRefused() {
    Assert.That(PythonSnippet.Run("def f() -> int:\n    return -18446744073709551616\n", "f"), Is.EqualTo("int -18446744073709551616"));
    Assert.That(PythonSnippet.Refusals("def f() -> int:\n    return len(frozenset([1,\n            2], [3]))\n"), Has.Some.Contains("error PLY1842: dict or set operation 'frozenset([1,…' is not supported by the Python frontend"));
  }

  /// <summary>A conditional expression of a number and a call that returns None is refused: the call could not run before its None is given.</summary>
  [Test]
  public void ConditionalOfNoneAndANumber_IsRefused()
    => Assert.That(PythonSnippet.Refusals("def g() -> None:\n    pass\n\ndef f(a: int) -> int:\n    return a if a else g()\n"),
      Has.Some.Contains("error PLY1802: 'the value None of g()' is not supported by the Python frontend"));

  [TestCase("    try:\n        pass\n    except* ValueError:\n        pass\n", "exception construct 'except*'")]
  [TestCase("    from math import floor\n", "an import inside a function")]
  [TestCase("    class C:\n        pass\n", "error PLY1840: 'nested class C' is outside the first Python subset")]
  [TestCase("    type T = int\n", "statement 'type'")]
  [TestCase("    nonlocal x\n", "error PLY1800: SyntaxError: name 'x' is parameter and nonlocal")]
  [TestCase("    match x:\n        case [z] as y:\n            pass\n", "match pattern '[z] as y' is not supported")]
  public void MoreUnsupportedStatements_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(x: int) -> int:\n" + body + "    return 0\n"), Has.Some.Contains(diagnostic));

  /// <summary>
  /// Only <c>if __name__ == "__main__":</c> is left out of the module; every other module-level if whose
  /// condition is no constant is decided where the module runs (#2039): the initializer evaluates its condition.
  /// </summary>
  [TestCase("if len('a') == 1:\n    pass\n")]
  [TestCase("if 'a':\n    pass\n")]
  [TestCase("X = 1\nif not X:\n    pass\n")]
  public void OtherModuleLevelIf_IsDecidedWhereTheModuleRuns(string statement)
    => Assert.That(PythonSnippet.Module("def f() -> int:\n    return 1\n\n" + statement).Initializer, Is.Not.Null);

  /// <summary>A condition that looks like a constant one, or like the main guard, but is none is an expression the module runs, refused by what it reads (#2039).</summary>
  [TestCase("if __name__ != \"__main__\":\n    pass\n", "PLY1833: '__name__'")]
  [TestCase("if name == \"__main__\":\n    pass\n", "PLY1833: 'name'")]
  [TestCase("if __name__ == \"main\":\n    pass\n", "PLY1833: '__name__'")]
  [TestCase("if __name__ == 1:\n    pass\n", "PLY1833: '__name__'")]
  [TestCase("from typing import Optional as TYPE_CHECKING\nif TYPE_CHECKING:\n    pass\n", "PLY1832: the function value 'TYPE_CHECKING'")]
  [TestCase("import typing\nif typing.Optional:\n    pass\n", "PLY1832: the function value 'typing.Optional'")]
  [TestCase("import sys\nif sys.TYPE_CHECKING:\n    pass\n", "PLY1833: 'sys.TYPE_CHECKING'")]
  [TestCase("if len('a').TYPE_CHECKING:\n    pass\n", "the attribute TYPE_CHECKING of a value of the type int")]
  public void OtherModuleLevelIf_RunsItsCondition(string statement, string refusal)
    => Assert.That(PythonSnippet.Refusals("def f() -> int:\n    return 1\n\n" + statement), Has.Some.Contains(refusal));

  /// <summary>The version the source is parsed for is one of the versions of the frontend.</summary>
  [TestCase(PythonFrontend.MinimumVersion - 1)]
  [TestCase(PythonFrontend.LatestVersion + 1)]
  public void VersionOutsideTheFrontend_IsAnArgumentError(int version)
    => Assert.That(() => PythonFrontend.Import("f.py", "x = 1\n", new PythonImportOptions { Version = version }), Throws.TypeOf<ArgumentOutOfRangeException>());

  /// <summary>The caveats describe what differs.</summary>
  [Test]
  public void Caveats_AreDescribed() {
    Assert.That(PythonFrontend.Describe(PythonFrontend.Widened), Does.Contain("converted"));
    Assert.That(PythonFrontend.Describe(PythonFrontend.ComplexPower), Does.Contain("complex"));
    var result = PythonSnippet.Import("def f(a: float, b: float) -> float:\n    return a ** b\n");
    Assert.That(result.Caveats.Select(caveat => caveat.Id), Is.EqualTo(new[] { PythonFrontend.ComplexPower }));
    Assert.That(result.Module!.Caveats, Is.EqualTo(new[] { PythonFrontend.ComplexPower }));
  }

  /// <summary>The forms the parser accepts in a plain function but the subset does not: coroutine syntax, unpacking, slices in a tuple, odd loop targets, raising what is no exception.</summary>
  [TestCase("await x", "error PLY1800: SyntaxError: 'await' outside async function")]
  [TestCase("async for y in a:\n        pass", "error PLY1800: SyntaxError: 'async for' outside async function")]
  [TestCase("b = [y async for y in a]", "error PLY1800: SyntaxError: asynchronous comprehension outside of an asynchronous function")]
  [TestCase("b = [*a]", "error PLY1820: sequence operation '*a in a display' is not supported")]
  [TestCase("b = a[1:2, 0]", "error PLY1821: slice form 'a[1:2, 0]' is not supported")]
  [TestCase("for a[0] in [1]:\n        pass", "error PLY1810: statement 'a loop variable other than names' is not supported")]
  [TestCase("b = x.to_bytes(2, order)", "error PLY1823: struct format or array typecode 'order' is not supported: the byte order is a constant \"little\" or \"big\"")]
  [TestCase("def g() -> int:\n        return 1\n    def g() -> int:\n        return 2", "error PLY1830: 'redefinition of g' is not supported for functions")]
  [TestCase("raise C()", "error PLY1843: exception construct 'raise C(), which is no exception' is not supported")]
  [TestCase("raise ValueError(msg='x')", "error PLY1843: exception construct 'an exception made with other arguments than a message: ValueError(msg='x')'")]
  [TestCase("try:\n        pass\n    except C:\n        pass", "error PLY1843: exception construct 'except C, which names no exception class'")]
  public void ParsedFormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals($"class C:\n    pass\n\ndef f(a: list[int], x: int, order: str) -> int:\n    {body}\n    return 0\n"), Has.Some.Contains(diagnostic));

}
