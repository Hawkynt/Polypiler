using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The methods of <c>str</c> the import lowers (#1743), case by case: the forms of their arguments the
/// fixture leaves out, and every form the import refuses. Each expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonStrMethodsTests {

  private static string Run(string body, string returns, params object[] arguments)
    => PythonOutcome.Interpreted(PythonSnippet.Module($"def f(s: str) -> {returns}:\n  return {body}\n"), new PythonCall("f", arguments), PythonOutcome.ShowPython);

  [TestCase("s.split(maxsplit=1, sep=',')", "a,b,c", "list ['a', 'b,c']")]
  [TestCase("s.split(maxsplit=1, sep=None)", " a b c ", "list ['a', 'b c ']")]
  [TestCase("s.rsplit(sep=None, maxsplit=1)", " a b c ", "list [' a b', 'c']")]
  [TestCase("s.split(sep=None)", " a  b ", "list ['a', 'b']")]
  [TestCase("s.split(',', True)", "a,b,c", "list ['a', 'b,c']")]
  [TestCase("s.split(',', -1)", "a,b,c", "list ['a', 'b', 'c']")]
  [TestCase("s.rsplit(',', 0)", "a,b,c", "list ['a,b,c']")]
  [TestCase("s.split()", "", "list []")]
  [TestCase("s.split(',')", "", "list ['']")]
  public void Split_IsWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "list[str]", text), Is.EqualTo(expected));

  [TestCase("s.startswith('b', None, None)", "abc", "bool False")]
  [TestCase("s.startswith('b', 1, None)", "abc", "bool True")]
  [TestCase("s.startswith(('x', 'a'))", "abc", "bool True")]
  [TestCase("s.startswith(())", "abc", "bool False")]
  [TestCase("s.endswith('b', 0, 2)", "abc", "bool True")]
  [TestCase("s.endswith('', 4)", "abc", "bool False")]
  [TestCase("s.endswith('', 3)", "abc", "bool True")]
  [TestCase("s.startswith('a', -3, -2)", "abc", "bool True")]
  [TestCase("s.endswith(('c', s), 0, -1)", "abc", "bool False")]
  public void Matches_IsWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "bool", text), Is.EqualTo(expected));

  [TestCase("s.strip(None)", "  a\u001c ", "str 'a'")]
  [TestCase("s.lstrip('ax')", "xaxbx", "str 'bx'")]
  [TestCase("s.rstrip('')", "ab ", "str 'ab '")]
  [TestCase("s.replace('a', 'b', True)", "aaa", "str 'baa'")]
  [TestCase("s.replace('', '-')", "ab", "str '-a-b-'")]
  [TestCase("s.replace('', '-', 2)", "ab", "str '-a-b'")]
  [TestCase("'-'.join(('x', s))", "y", "str 'x-y'")]
  [TestCase("s.join(())", "y", "str ''")]
  public void Text_IsWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "str", text), Is.EqualTo(expected));

  [Test]
  public void JoinOfAListOfStr_IsWhatCPythonGives()
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module("def f(s: str) -> str:\n  xs = ['a', s]\n  return s.join(xs)\n"),
      new PythonCall("f", [", "]), PythonOutcome.ShowPython), Is.EqualTo("str 'a, , '"));

  [TestCase("s.split('')", "ValueError")]
  [TestCase("s.rsplit('', 1)", "ValueError")]
  public void AnEmptySeparator_RaisesValueError(string body, string raised)
    => Assert.That(Run(body, "list[str]", "a"), Does.Contain(raised));

  [TestCase("s.strip(chars='x')", "strip() with the keyword argument chars")]
  [TestCase("s.replace('a', 'b', count=1)", "replace() with the keyword argument count")]
  [TestCase("s.join()", "join() with 0 arguments, which raises TypeError,")]
  [TestCase("s.join([s], [s])", "join() with 2 arguments, which raises TypeError,")]
  [TestCase("s.replace('a')", "replace() with 1 arguments, which raises TypeError,")]
  [TestCase("s.replace('a', 'b', 1, 2)", "replace() with 4 arguments, which raises TypeError,")]
  [TestCase("s.startswith()", "startswith() with 0 arguments, which raises TypeError,")]
  [TestCase("s.endswith('a', 1, 2, 3)", "endswith() with 4 arguments, which raises TypeError,")]
  [TestCase("s.strip('a', 'b')", "strip() with 2 arguments, which raises TypeError,")]
  [TestCase("s.rsplit(',', 1, 2)", "rsplit() with 3 arguments, which raises TypeError,")]
  [TestCase("s.replace(1, 'b')", "a string method's argument of the type int, which raises TypeError,")]
  [TestCase("s.replace('a', 'b', 'c')", "a string method's argument of the type str, which raises TypeError,")]
  [TestCase("s.split(',', 1.5)", "a string method's argument of the type float, which raises TypeError,")]
  [TestCase("s.startswith(('a', 1))", "a string method's argument of the type int, which raises TypeError,")]
  [TestCase("s.join([1])", "join() of a value of the type list[int], which is no list of str,")]
  [TestCase("s.join(s)", "join() of a value of the type str, which is no list of str,")]
  public void AFormCPythonRefusesOrTheImportDoesNotTake_IsRefused(string body, string operation)
    => Assert.That(PythonSnippet.Refusals($"def f(s: str) -> str:\n  return {body}\n"), Has.Some.Contains($"error PLY1802: '{operation}' is not supported"));

  [TestCase("split")]
  [TestCase("strip")]
  [TestCase("startswith")]
  [TestCase("join")]
  public void TheMethodsOfBytes_AreStillRefused(string method)
    => Assert.That(PythonSnippet.Refusals($"def f(b: bytes) -> int:\n  return len(b.{method}(b))\n"), Has.Some.Contains($"error PLY1822: string operation '{method}' is not supported"));

}
