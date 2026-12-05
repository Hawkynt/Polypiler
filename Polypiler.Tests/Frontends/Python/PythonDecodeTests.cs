using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>bytes.decode</c> and <c>str(b, encoding)</c> (#1854) beyond the fixture: the order of evaluation,
/// the catch of the error, and the forms the import refuses. Each expected value is CPython 3.14's.
/// </summary>
[TestFixture]
public sealed class PythonDecodeTests {

  [TestCase("    return b'caf\\xc3\\xa9'.decode()\n", "String café")]
  [TestCase("    return bytes([n]).decode('latin_1')\n", "String È")]
  [TestCase("    return bytes([65, n]).decode('ascii', 'replace')\n", "String A\ufffd")]
  [TestCase("    return str(bytes([n, 66]), 'utf-8', 'ignore')\n", "String B")]
  [TestCase("    return str(object=bytes([67]), encoding='utf-8')\n", "String C")]
  [TestCase("    try:\n        return bytes([n]).decode()\n    except UnicodeDecodeError as e:\n        return str(e)\n", "String 'utf-8' codec can't decode byte 0xc8 in position 0: unexpected end of data")]
  [TestCase("    try:\n        return bytes([1, n, 1]).decode()\n    except ValueError as e:\n        return str(e)\n", "String 'utf-8' codec can't decode byte 0xc8 in position 1: invalid continuation byte")]
  // UnicodeDecodeError is a ValueError, and so an Exception.
  [TestCase("    try:\n        return bytes([n]).decode('ascii')\n    except Exception:\n        return 'caught'\n", "String caught")]
  [TestCase("    return str(object=n)\n", "String 200")]
  // A handler of ValueError around no decode: the module decodes elsewhere.
  [TestCase("    try:\n        return str(n // 0)\n    except ValueError as e:\n        return str(e)\n    except ZeroDivisionError:\n        return 'zero ' + b'x'.decode()\n", "String zero x")]
  // isinstance asks what a handler asks: a decode error is a ValueError and an Exception, no OSError.
  [TestCase("    try:\n        return bytes([n]).decode()\n    except Exception as e:\n        return str(isinstance(e, ValueError)) + str(isinstance(e, OSError)) + str(isinstance(e, UnicodeDecodeError)) + str(isinstance(e, KeyError))\n", "String TrueFalseTrueFalse")]
  [TestCase("    try:\n        return str(n // 0)\n    except Exception as e:\n        return str(isinstance(e, ValueError)) + b'x'.decode()\n", "String Falsex")]
  public void TheResult_IsCPythons(string body, string expected)
    => Assert.That(PythonSnippet.Run("def f(n: int) -> str:\n" + body, "f", 200L), Is.EqualTo(expected));

  [TestCase("    return b'x'.decode('cp1252')\n", "string operation 'decode from cp1252' is not supported by the Python frontend; UTF-8, ASCII and Latin-1 are")]
  [TestCase("    return b'x'.decode(str(n))\n", "string operation 'decode from an encoding that is no constant' is not supported")]
  [TestCase("    return b'x'.decode('utf-8', 'surrogateescape')\n", "string operation 'decode with the error handler surrogateescape' is not supported by the Python frontend; strict, replace and ignore are")]
  [TestCase("    return b'x'.decode('utf-8', str(n))\n", "string operation 'decode with an error handler that is no constant' is not supported")]
  [TestCase("    return b'x'.decode('utf-8', 'strict', 1)\n", "string operation 'decode with these arguments' is not supported")]
  [TestCase("    return b'x'.decode(encoding='utf-8', final=True)\n", "string operation 'decode with these arguments' is not supported")]
  [TestCase("    return str(n, 'utf-8')\n", "str() of a value of the type int with an encoding")]
  [TestCase("    return str(b'x', 'utf-16')\n", "string operation 'decode from utf-16' is not supported")]
  [TestCase("    return str(encoding='utf-8')\n", "without its object")]
  [TestCase("    return str(b'x', 'utf-8', 'strict', 1)\n", "string operation 'str(b'x', 'utf-8', 'strict', 1)' is not supported")]
  [TestCase("    return str(b'x', 'utf-8', foo='strict')\n", "is not supported")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> str:\n" + body), Has.Some.Contains(diagnostic));

}
