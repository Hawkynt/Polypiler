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

  [TestCase("s.find('a', None, None)", "banana", "int 1")]
  [TestCase("s.find('a', -2)", "banana", "int 5")]
  [TestCase("s.find('a', 2, -1)", "banana", "int 3")]
  [TestCase("s.find('a', True)", "banana", "int 1")]
  [TestCase("s.find('a', 10)", "banana", "int -1")]
  [TestCase("s.find('', -10)", "abc", "int 0")]
  [TestCase("s.find('', 3)", "abc", "int 3")]
  [TestCase("s.find('', 4)", "abc", "int -1")]
  [TestCase("s.find('c', 1, 1)", "abc", "int -1")]
  [TestCase("s.find('b', 2, 1)", "abc", "int -1")]
  [TestCase("s.rfind('a', None, 3)", "banana", "int 1")]
  [TestCase("s.rfind('', 10)", "abc", "int -1")]
  [TestCase("s.rfind('', -1)", "abc", "int 3")]
  [TestCase("s.rfind('an', 0, 4)", "banana", "int 1")]
  [TestCase("s.find('x', 1)", "\U0001F600x\U0001F600x", "int 1")]
  [TestCase("s.rfind('x', 0, 3)", "\U0001F600x\U0001F600x", "int 1")]
  public void Find_IsWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "int", text), Is.EqualTo(expected));

  [TestCase("s.partition('=')[0]", "a=b", "str 'a'")]
  [TestCase("s.partition('=')[2]", "a=b=c", "str 'b=c'")]
  [TestCase("s.rpartition('=')[0]", "a=b=c", "str 'a=b'")]
  [TestCase("s.partition('x')[0] + s.partition('x')[1]", "ab", "str 'ab'")]
  [TestCase("s.rpartition('x')[2]", "ab", "str 'ab'")]
  [TestCase("s.rpartition('abc')[2]", "ab", "str 'ab'")]
  [TestCase("s.removeprefix('')", "ab", "str 'ab'")]
  [TestCase("s.removesuffix('ab')", "ab", "str ''")]
  [TestCase("s.removesuffix('xab')", "ab", "str 'ab'")]
  [TestCase("s.ljust(5)", "ab", "str 'ab   '")]
  [TestCase("s.center(4)", "a", "str ' a  '")]
  [TestCase("s.center(5, s)", "x", "str 'xxxxx'")]
  [TestCase("s.rjust(-1)", "ab", "str 'ab'")]
  [TestCase("s.ljust(True, 'x')", "", "str 'x'")]
  [TestCase("s.zfill(4)", "-", "str '-000'")]
  [TestCase("s.zfill(3)", "", "str '000'")]
  [TestCase("s.zfill(4)", "+\U0001F600", "str '+00\U0001F600'")]
  public void PartitionAndPadding_AreWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "str", text), Is.EqualTo(expected));

  [TestCase("s.splitlines(2)", "a\r\nb", "list ['a\\r\\n', 'b']")]
  [TestCase("s.splitlines(False)", "a\r\nb", "list ['a', 'b']")]
  [TestCase("s.splitlines(keepends=True)", "\u2028\u2029", "list ['\\u2028', '\\u2029']")]
  [TestCase("s.splitlines()", "\r", "list ['']")]
  public void Splitlines_IsWhatCPythonGives(string body, string text, string expected)
    => Assert.That(Run(body, "list[str]", text), Is.EqualTo(expected));

  [TestCase("s.partition(s)[0]", "", "ValueError")]
  [TestCase("s.rpartition(s)[0]", "", "ValueError")]
  [TestCase("s.ljust(3, s)", "ab", "TypeError")]
  [TestCase("s.center(3, s)", "", "TypeError")]
  public void AnEmptySeparatorOrAWideFill_Raises(string body, string text, string raised)
    => Assert.That(Run(body, "str", text), Does.Contain(raised));

  [TestCase("str(s.partition('='))", "a tuple of the types str, str, str; a tuple holds numbers, bytes, enum members, objects and tuples of them, and partition() is taken apart where it is called")]
  [TestCase("s.rpartition('=')[0:2][0]", "a tuple of the types str, str, str; a tuple holds numbers, bytes, enum members, objects and tuples of them, and rpartition() is taken apart where it is called")]
  [TestCase("s.partition('')[0]", "partition() of an empty separator, which raises ValueError,")]
  [TestCase("s.rpartition('')[0]", "rpartition() of an empty separator, which raises ValueError,")]
  [TestCase("s.ljust(3, 'ab')", "ljust() of a fill character that is not one character, which raises TypeError,")]
  [TestCase("s.center(3, '')", "center() of a fill character that is not one character, which raises TypeError,")]
  [TestCase("s.find('a', start=1)", "find() with the keyword argument start")]
  [TestCase("s.ljust(3, fillchar='x')", "ljust() with the keyword argument fillchar")]
  [TestCase("s.splitlines(ends=True)", "splitlines() with the keyword argument ends")]
  [TestCase("str(s.find())", "find() with 0 arguments, which raises TypeError,")]
  [TestCase("str(s.rfind('a', 1, 2, 3))", "rfind() with 4 arguments, which raises TypeError,")]
  [TestCase("s.partition()[0]", "partition() with 0 arguments, which raises TypeError,")]
  [TestCase("s.rpartition('a', 'b')[0]", "rpartition() with 2 arguments, which raises TypeError,")]
  [TestCase("s.removeprefix()", "removeprefix() with 0 arguments, which raises TypeError,")]
  [TestCase("s.zfill()", "zfill() with 0 arguments, which raises TypeError,")]
  [TestCase("s.zfill(1, 2)", "zfill() with 2 arguments, which raises TypeError,")]
  [TestCase("s.ljust()", "ljust() with 0 arguments, which raises TypeError,")]
  [TestCase("s.center(1, 'a', 'b')", "center() with 3 arguments, which raises TypeError,")]
  [TestCase("s.splitlines(True, 1)[0]", "splitlines() with 2 arguments, which raises TypeError,")]
  [TestCase("s.splitlines(True, keepends=True)[0]", "splitlines() with 2 arguments, which raises TypeError,")]
  [TestCase("str(s.find(1))", "a string method's argument of the type int, which raises TypeError,")]
  [TestCase("s.ljust('a')", "a string method's argument of the type str, which raises TypeError,")]
  [TestCase("s.ljust(1, 2)", "a string method's argument of the type int, which raises TypeError,")]
  [TestCase("s.splitlines(1.5)[0]", "a string method's argument of the type float, which raises TypeError,")]
  [TestCase("str(s.find('a', 1.5))", "a string method's argument of the type float, which raises TypeError,")]
  public void ASearchOrPaddingCPythonRefuses_IsRefused(string body, string operation)
    => Assert.That(PythonSnippet.Refusals($"def f(s: str) -> str:\n  return {body}\n"), Has.Some.Contains($"error PLY1802: '{operation}' is not supported"));

  [TestCase("split")]
  [TestCase("strip")]
  [TestCase("startswith")]
  [TestCase("join")]
  [TestCase("partition")]
  [TestCase("splitlines")]
  public void TheMethodsOfBytes_AreStillRefused(string method)
    => Assert.That(PythonSnippet.Refusals($"def f(b: bytes) -> int:\n  return len(b.{method}(b))\n"), Has.Some.Contains($"error PLY1822: string operation '{method}' is not supported"));

}
