using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// A module written back as Python raises and catches Python's own <c>struct.error</c> (#2016), not a
/// class of its own that other code's <c>except struct.error</c> would miss; a class of the program
/// that has the name the other targets give it stays a class.
/// </summary>
[TestFixture]
public sealed class PythonStructErrorWrittenBackTests {

  private const string Source = "import struct\n\n\n"
    + "def unpack(n: int) -> str:\n    try:\n        return str(struct.unpack('<i', bytes(n))[0])\n    except struct.error as e:\n        return 'error: ' + str(e)\n\n\n"
    + "def pack(n: int) -> str:\n    try:\n        if n < 0:\n            raise ValueError('negative')\n        return str(struct.pack('<B', n)[0])\n"
    + "    except (struct.error, ValueError) as e:\n        return 'caught: ' + str(e)\n\n\n"
    + "def raised(n: int) -> int:\n    if n > 1:\n        raise struct.error('too big')\n    return n\n";

  [Test]
  public void StructError_IsWrittenAsTheBuiltInOfTheModuleStruct() {
    var translated = PythonFixtures.Translate(PythonSnippet.Module(Source));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(translated.Source, Does.Contain("import struct\n").And.Contain("raise struct.error(\"too big\")").And.Contain("struct.error"));
    Assert.That(translated.Source, Does.Not.Contain("StructError"));
  }

  [Test]
  public void AClassOfTheProgramOfTheSameName_StaysAClass() {
    var translated = PythonFixtures.Translate(PythonSnippet.Module("class StructError(Exception):\n    pass\n\n\ndef f(n: int) -> int:\n    if n > 1:\n        raise StructError('x')\n    return n\n"));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(translated.Source, Does.Contain("class StructError(Exception):"));
  }

  /// <summary>
  /// Python's UnicodeEncodeError takes five arguments, not a message, so the module raises one of its
  /// own of that name, derived from ValueError, as before #2016.
  /// </summary>
  [Test]
  public void UnicodeEncodeError_StaysAClassOfTheModule() {
    var translated = PythonFixtures.Translate(PythonSnippet.Module("def f(n: int) -> int:\n    return len(chr(55296 + n).encode())\n"));
    Assert.That(translated.Problems, Is.Empty);
    Assert.That(translated.Source, Does.Contain("class UnicodeEncodeError(ValueError):").And.Contain("raise UnicodeEncodeError("));
  }

  /// <summary>The Python name of a class: of the library, the built-in a declared class stands for, or the class's own.</summary>
  [Test]
  public void ThePythonNameOfAClass_IsItsBuiltInElseItsName() {
    Assert.That(Classes.PythonName(IrExceptionClass.ArgumentException), Is.EqualTo("ValueError"));
    Assert.That(Classes.PythonName(new IrClassType("StructError") { Builtin = "struct.error" }), Is.EqualTo("struct.error"));
    Assert.That(Classes.PythonName(new IrClassType("StructError")), Is.EqualTo("StructError"));
  }

}
