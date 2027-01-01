using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>open()</c>, the file objects, <c>os</c> and the OS exceptions (#1761) case by case: the encodings
/// by their aliases, what CPython refuses of the arguments and where, the methods of a binary file,
/// the aliases of <c>OSError</c> and every order of handlers, and each use the import refuses. Every
/// expected value is CPython 3.14's, each snippet run in a fresh directory; the fixture
/// <c>tests/fixtures/python/files</c> holds the rest.
/// </summary>
[TestFixture]
public sealed class PythonFilesTests {

  private const string Header = "import os\nfrom os import path, remove\n\n\n";

  // Generated from CPython 3.14.10: each f(n) run in a fresh directory.
  private static readonly object[] _cases = [
    new object[] { "def f(n: int) -> str:\n    with open(\"a\", \"w\", encoding=\"UTF8\") as o:\n        o.write(\"h\\u00e9\")\n    with open(\"a\", \"rb\") as i:\n        size = len(i.read())\n    with open(\"a\", encoding=\"Latin-1\") as t:\n        text = t.read()\n    os.remove(\"a\")\n    return str(size) + \" \" + text\n", 0L, "str '3 hÃ©'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"a\", \"w\", encoding=\"utf_8_sig\") as o:\n        o.write(\"x\")\n    with open(\"a\", \"rb\") as i:\n        size = len(i.read())\n    os.remove(\"a\")\n    return str(size)\n", 0L, "str '4'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"a\", \"w\", encoding=\"US-ASCII\") as o:\n        o.write(\"x\")\n    with open(\"a\", \"rb\") as i:\n        size = len(i.read())\n    os.remove(\"a\")\n    return str(size)\n", 0L, "str '1'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"a\", \"w\", encoding=\"UTF16\") as o:\n        o.write(\"xy\")\n    with open(\"a\", \"rb\") as i:\n        size = len(i.read())\n    os.remove(\"a\")\n    return str(size)\n", 0L, "str '6'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"a\", \"w\", encoding=None, newline=None) as o:\n        o.write(\"x\")\n    with open(file=\"a\", mode=\"r\") as i:\n        text = i.read()\n    os.remove(\"a\")\n    return text\n", 0L, "str 'x'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"rbb\")\n    except ValueError as e:\n        return str(e)\n    return \"none\"\n", 0L, "str \"invalid mode: 'rbb'\"" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"rb\", encoding=\"utf-8\")\n    except ValueError as e:\n        return str(e)\n    return \"none\"\n", 0L, "str \"binary mode doesn't take an encoding argument\"" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"wb\", newline=\"\")\n    except ValueError as e:\n        return str(e)\n    return \"none\"\n", 0L, "str \"binary mode doesn't take a newline argument\"" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"w\", newline=\"x\")\n        result = \"none\"\n    except ValueError as e:\n        result = str(e)\n    made = os.path.exists(\"a\")\n    if made:\n        os.remove(\"a\")\n    return result + \" \" + str(made)\n", 0L, "str 'illegal newline value: x True'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"q\")\n    except ValueError as e:\n        return str(e)\n    return \"none\"\n", 0L, "str \"invalid mode: 'q'\"" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"rt\", encoding=\"klingon\")\n    except LookupError:\n        return \"lookup\"\n    except FileNotFoundError:\n        return \"missing\"\n    return \"none\"\n", 0L, "str 'missing'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"a\", \"a\", encoding=\"klingon\")\n        result = \"none\"\n    except LookupError:\n        result = \"lookup\"\n    made = os.path.exists(\"a\")\n    if made:\n        os.remove(\"a\")\n    return result + \" \" + str(made)\n", 0L, "str 'lookup True'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"b\", \"wb\") as o:\n        o.write(b\"ab\\ncd\\n\")\n    with open(\"b\", \"rb\") as i:\n        lines = i.readlines()\n    count = 0\n    with open(\"b\", \"rb\") as j:\n        for line in j:\n            count += len(line)\n    with open(\"b\", \"rb\") as k:\n        first = k.readline()\n    os.remove(\"b\")\n    return str(len(lines)) + \" \" + str(count) + \" \" + str(len(first))\n", 0L, "str '2 6 3'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"missing\")\n    except IOError as e:\n        return str(e.errno) + \" \" + str(len(e.strerror) > 0)\n    return \"none\"\n", 0L, "str '2 True'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"missing\")\n    except EnvironmentError:\n        return \"environment\"\n    return \"none\"\n", 0L, "str 'environment'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        open(\"missing\")\n    except PermissionError:\n        return \"permission\"\n    except Exception:\n        return \"exception\"\n    return \"none\"\n", 0L, "str 'exception'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        try:\n            open(\"missing\")\n        except FileExistsError:\n            return \"exists\"\n    except FileNotFoundError as e:\n        return \"outer \" + e.filename\n    return \"none\"\n", 0L, "str 'outer missing'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        if n > 0:\n            raise KeyError(\"k\")\n        open(\"missing\")\n    except (KeyError, FileNotFoundError):\n        return \"either\"\n    return \"none\"\n", 1L, "str 'either'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        if n > 0:\n            raise KeyError(\"k\")\n        open(\"missing\")\n    except (KeyError, FileNotFoundError):\n        return \"either\"\n    return \"none\"\n", 0L, "str 'either'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"d\", \"wb\") as o:\n        o.write(b\"\\xff\")\n    try:\n        with open(\"d\") as i:\n            i.read()\n        result = \"read\"\n    except OSError:\n        result = \"oserror\"\n    except UnicodeDecodeError:\n        result = \"decode\"\n    os.remove(\"d\")\n    return result\n", 0L, "str 'decode'" },
    new object[] { "def f(n: int) -> str:\n    try:\n        os.remove(\"missing\")\n    except:\n        return \"bare\"\n    return \"none\"\n", 0L, "str 'bare'" },
    new object[] { "def f(n: int) -> str:\n    with open(\"e\", \"x\") as o:\n        o.write(\"e\")\n    found = path.exists(\"e\")\n    remove(\"e\")\n    return str(found) + \" \" + str(path.exists(\"e\"))\n", 0L, "str 'True False'" },
    new object[] { "def f(n: int) -> str:\n    o = open(\"c\", \"a\")\n    o.write(\"c\")\n    o.close()\n    o.close()\n    with open(\"c\") as i:\n        first = i.read()\n        second = i.read()\n    os.remove(\"c\")\n    return first + \"|\" + second + \"|\" + str(i.closed)\n", 0L, "str 'c||True'" },
  ];

  /// <summary>A call in a fresh host of its own, an empty directory on Linux, and the files it left.</summary>
  private static (string Outcome, int Left) Run(string source, long n) {
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(Header + source), host);
      return (PythonOutcome.ShowPython(instance.Call("f", new System.Numerics.BigInteger(n))), host.Files.Count);
    } catch (IrException exception) {
      return ("raise " + PythonOutcome.Exception(exception.Class.Name), host.Files.Count);
    }
  }

  [TestCaseSource(nameof(_cases))]
  public void TheImport_DoesWhatCPythonDid(string source, long n, string expected)
    => Assert.That(Run(source, n), Is.EqualTo((expected, 0)));

  [TestCase("def f(p: str) -> int:\n    with open(p) as f:\n        return f.seek(0)\n", "error PLY1833: 'f.seek' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: str) -> str:\n    with open(p, buffering=0) as f:\n        return f.read()\n", "error PLY1833: 'open(…, buffering=…)' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: str) -> str:\n    with open(p, \"r\", -1, None, None, None, True, None, 1) as f:\n        return f.read()\n", "error PLY1833: 'open(…, buffering=…)'")]
  [TestCase("def f(p: str, e: str) -> str:\n    with open(p, encoding=e) as f:\n        return f.read()\n", "error PLY1802: 'open() of the encoding e, which is no constant,' is not supported by the Python frontend")]
  [TestCase("def f(p: str, m: str) -> str:\n    with open(p, m) as f:\n        return f.read()\n", "error PLY1802: 'open() of the mode m, which is no constant,' is not supported by the Python frontend")]
  [TestCase("def f(p: str, m: str) -> str:\n    with open(p, newline=m) as f:\n        return f.read()\n", "error PLY1802: 'open() of the newline m, which is no constant,' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> str:\n    with open(p, encoding=\"cp1252\") as f:\n        return f.read()\n", "error PLY1833: 'open(…, encoding='cp1252')' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: str) -> str:\n    with open(p, \"r+\") as f:\n        return f.read()\n", "error PLY1833: 'open(…, 'r+')' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: int) -> str:\n    with open(p) as f:\n        return f.read()\n", "error PLY1802: 'open() of a path of the type int' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> str:\n    with open(mode=\"r\") as f:\n        return f.read()\n", "error PLY1802: 'open(mode=\"r\")' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> str:\n    with open(p) as f:\n        return f.read(2)\n", "error PLY1833: 'f.read(2)' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: str) -> int:\n    with open(p, \"w\") as f:\n        return f.write(s=p)\n", "error PLY1833: 'f.write' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: str) -> int:\n    with open(p, \"w\") as f:\n        return f.write(p, p)\n", "error PLY1802: 'f.write(p, p)' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> int:\n    with open(p, \"wb\") as f:\n        return f.write(p)\n", "error PLY1802: 'f.write of a str, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> str:\n    with open(p) as f:\n        return f.name\n", "error PLY1802: 'the attribute name of a value of the type TextIOWrapper, which raises AttributeError,' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> None:\n    os.remove(p, p)\n", "error PLY1833: 'os.remove' is neither part of this import nor in the Python call map")]
  [TestCase("def f(p: int) -> bool:\n    return os.path.exists(p)\n", "error PLY1802: 'os.path.exists of a path of the type int' is not supported by the Python frontend")]
  [TestCase("def f(p: str) -> str:\n    return os.path.sep\n", "error PLY1832")]
  [TestCase("def f(p: str) -> str:\n    return os.path.join(p, p)\n", "error PLY1833")]
  public void Uses_OutsideTheSubset_AreRefused(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals(Header + source)), Does.Contain(named));

  [TestCase("r", IrHostMode.Read, false, false)]
  [TestCase("rt", IrHostMode.Read, false, false)]
  [TestCase("wb", IrHostMode.Write, true, false)]
  [TestCase("ab", IrHostMode.Append, true, false)]
  [TestCase("x", IrHostMode.Exclusive, false, false)]
  [TestCase("r+", IrHostMode.Read, false, true)]
  public void AMode_IsWhatCPythonReads(string mode, IrHostMode how, bool binary, bool updating)
    => Assert.That(Files.Mode(mode), Is.EqualTo((how, binary, updating)));

  [TestCase("rr")]
  [TestCase("rz")]
  [TestCase("b")]
  [TestCase("rw")]
  [TestCase("rbt")]
  [TestCase("")]
  public void AMode_CPythonRefuses_IsNone(string mode) => Assert.That(Files.Mode(mode), Is.Null);

  [TestCase("utf-8", IrTextEncoding.Utf8)]
  [TestCase("UTF8", IrTextEncoding.Utf8)]
  [TestCase("u8", IrTextEncoding.Utf8)]
  [TestCase("utf", IrTextEncoding.Utf8)]
  [TestCase("utf8_ucs2", IrTextEncoding.Utf8)]
  [TestCase("utf8_ucs4", IrTextEncoding.Utf8)]
  [TestCase("cp65001", IrTextEncoding.Utf8)]
  [TestCase("utf-8-sig", IrTextEncoding.Utf8Sig)]
  [TestCase("latin-1", IrTextEncoding.Latin1)]
  [TestCase("latin1", IrTextEncoding.Latin1)]
  [TestCase("latin", IrTextEncoding.Latin1)]
  [TestCase("L1", IrTextEncoding.Latin1)]
  [TestCase("iso-8859-1", IrTextEncoding.Latin1)]
  [TestCase("iso8859-1", IrTextEncoding.Latin1)]
  [TestCase("8859", IrTextEncoding.Latin1)]
  [TestCase("cp819", IrTextEncoding.Latin1)]
  [TestCase("iso-ir-100", IrTextEncoding.Latin1)]
  [TestCase("csisolatin1", IrTextEncoding.Latin1)]
  [TestCase("ibm819", IrTextEncoding.Latin1)]
  [TestCase("ascii", IrTextEncoding.Ascii)]
  [TestCase("US-ASCII", IrTextEncoding.Ascii)]
  [TestCase("646", IrTextEncoding.Ascii)]
  [TestCase("us", IrTextEncoding.Ascii)]
  [TestCase("ansi_x3.4_1968", IrTextEncoding.Ascii)]
  [TestCase("ansi_x3_4_1968", IrTextEncoding.Ascii)]
  [TestCase("ansi_x3.4_1986", IrTextEncoding.Ascii)]
  [TestCase("cp367", IrTextEncoding.Ascii)]
  [TestCase("csascii", IrTextEncoding.Ascii)]
  [TestCase("ibm367", IrTextEncoding.Ascii)]
  [TestCase("iso646-us", IrTextEncoding.Ascii)]
  [TestCase("iso_646.irv_1991", IrTextEncoding.Ascii)]
  [TestCase("iso-ir-6", IrTextEncoding.Ascii)]
  [TestCase("utf-16", IrTextEncoding.Utf16)]
  [TestCase("utf16", IrTextEncoding.Utf16)]
  [TestCase("U16", IrTextEncoding.Utf16)]
  public void AnEncoding_IsFoundByItsAlias(string name, IrTextEncoding encoding) => Assert.That(Files.Encoding(name), Is.EqualTo(encoding));

  /// <summary>The aliases checked against CPython's own codec registry.</summary>
  [Test, Category("EndToEnd")]
  public void TheAliases_AreCPythons() {
    var names = typeof(PythonFilesTests).GetMethod(nameof(AnEncoding_IsFoundByItsAlias))!.GetCustomAttributes(typeof(TestCaseAttribute), false).Cast<TestCaseAttribute>()
      .Select(test => ((string)test.Arguments[0]!, (IrTextEncoding)test.Arguments[1]!)).ToList();
    var codec = new Dictionary<IrTextEncoding, string> {
      [IrTextEncoding.Utf8] = "utf-8", [IrTextEncoding.Utf8Sig] = "utf-8-sig", [IrTextEncoding.Latin1] = "iso8859-1", [IrTextEncoding.Ascii] = "ascii", [IrTextEncoding.Utf16] = "utf-16"
    };
    var script = "import codecs, sys\nfor line in sys.stdin.read().split('\\n'):\n    if line:\n        print(codecs.lookup(line).name)\n";
    var start = new System.Diagnostics.ProcessStartInfo(PythonOracle.Interpreter, ["-I", "-c", script]) { RedirectStandardInput = true, RedirectStandardOutput = true };
    using var process = System.Diagnostics.Process.Start(start)!;
    process.StandardInput.Write(string.Join("\n", names.Select(name => name.Item1)));
    process.StandardInput.Close();
    // print() ends a line with the platform's separator.
    var found = process.StandardOutput.ReadToEnd().ReplaceLineEndings("\n").Split('\n', System.StringSplitOptions.RemoveEmptyEntries);
    process.WaitForExit();
    Assert.That(found, Is.EqualTo(names.Select(name => codec[name.Item2])));
  }

  [TestCase("klingon")]
  [TestCase("utf-9")]
  public void AnotherName_IsNoEncodingNorACodecOfCPython(string name) => Assert.That((Files.Encoding(name), Files.IsOtherCodec(name)), Is.EqualTo(((IrTextEncoding?)null, false)));

  [TestCase("cp1252")]
  [TestCase("iso8859-15")]
  [TestCase("iso-8859-2")]
  [TestCase("utf-32")]
  [TestCase("utf32")]
  [TestCase("utf-16-le")]
  [TestCase("utf-7")]
  [TestCase("latin-9")]
  [TestCase("mac-roman")]
  [TestCase("koi8-r")]
  [TestCase("big5")]
  [TestCase("gbk")]
  [TestCase("euc-jp")]
  [TestCase("shift_jis")]
  [TestCase("windows-1252")]
  [TestCase("hz")]
  [TestCase("johab")]
  [TestCase("ptcp154")]
  [TestCase("tis-620")]
  [TestCase("charmap")]
  [TestCase("idna")]
  [TestCase("punycode")]
  [TestCase("raw_unicode_escape")]
  [TestCase("unicode_escape")]
  [TestCase("palmos")]
  [TestCase("hp-roman8")]
  [TestCase("kz1048")]
  public void AnotherCodecOfCPython_IsRefusedRatherThanUnknown(string name) => Assert.That((Files.Encoding(name), Files.IsOtherCodec(name)), Is.EqualTo(((IrTextEncoding?)null, true)));

  [TestCase(null, IrNewline.Universal)]
  [TestCase("", IrNewline.Untranslated)]
  [TestCase("\n", IrNewline.Lf)]
  [TestCase("\r\n", IrNewline.Crlf)]
  [TestCase("\r", IrNewline.Cr)]
  [TestCase("x", null)]
  public void ANewline_IsWhatCPythonReads(string? newline, IrNewline? expected) => Assert.That(Files.Newline(newline), Is.EqualTo(expected));

  [TestCase("read", "str")]
  [TestCase("readline", "str")]
  [TestCase("readlines", "list[str]")]
  [TestCase("write", "int")]
  [TestCase("close", "None")]
  [TestCase("__enter__", "TextIOWrapper")]
  [TestCase("__exit__", "bool")]
  [TestCase("seek", "unknown")]
  public void AMethod_OfATextFile_HasItsType(string name, string type) => Assert.That(Files.MethodResult(PyType.TextFile, name).ToString(), Is.EqualTo(type));

  [Test]
  public void ABinaryFile_ReadsBytes() {
    Assert.That((Files.MethodResult(PyType.BinaryFile, "read").ToString(), PyType.BinaryFile.ToString()), Is.EqualTo(("bytes", "BufferedIOBase")));
    Assert.That(PyTypes.Ir(PyType.BinaryFile), Is.EqualTo(IrType.Object(PyFileClass.Bytes.Type)));
  }

  [Test]
  public void TheAttributes_OfAnOsError_AreTyped() {
    var error = PyType.Object(Classes.Builtin("FileNotFoundError"));
    Assert.That(new[] { "errno", "filename", "strerror", "args" }.Select(name => Files.OsErrorAttribute(error, name)?.ToString()), Is.EqualTo(new[] { "int", "str", "str", null }));
    Assert.That(Files.OsErrorAttribute(PyType.Object(Classes.Builtin("ValueError")), "errno"), Is.Null);
    Assert.That(Files.OsErrorAttribute(PyType.Int, "errno"), Is.Null);
  }

  [Test]
  public void TheAliases_OfOsError_AreOsError()
    => Assert.That(new[] { "IOError", "EnvironmentError" }.Select(name => Classes.Builtin(name)), Has.All.SameAs(Classes.Builtin("OSError")));

  [TestCase("OSError", IrIoErrorKind.InvalidData, false)]
  [TestCase("FileNotFoundError", IrIoErrorKind.NotFound, true)]
  [TestCase("PermissionError", IrIoErrorKind.PermissionDenied, true)]
  [TestCase("FileExistsError", IrIoErrorKind.AlreadyExists, true)]
  [TestCase("IsADirectoryError", IrIoErrorKind.IsADirectory, true)]
  [TestCase("NotADirectoryError", IrIoErrorKind.NotADirectory, true)]
  [TestCase("UnicodeDecodeError", IrIoErrorKind.InvalidData, true)]
  public void AHandler_SelectsTheErrorOfTheHostByItsKind(string name, IrIoErrorKind kind, bool equal)
    => Assert.That(Classes.Selects(Classes.Builtin(name)), Is.EqualTo(((IrIoErrorKind, bool)?)(kind, equal)));

  [Test]
  public void AHandlerOfAnotherClass_SelectsNoKind() => Assert.That(Classes.Selects(Classes.Builtin("ValueError")), Is.Null);

  [TestCase(IrIoErrorKind.NotFound, 2)]
  [TestCase(IrIoErrorKind.PermissionDenied, 13)]
  [TestCase(IrIoErrorKind.AlreadyExists, 17)]
  [TestCase(IrIoErrorKind.IsADirectory, 21)]
  [TestCase(IrIoErrorKind.NotADirectory, 20)]
  [TestCase(IrIoErrorKind.ValueTooLarge, 75)]
  [TestCase(IrIoErrorKind.InvalidArgument, 22)]
  [TestCase(IrIoErrorKind.Other, 0)]
  [TestCase(IrIoErrorKind.InvalidData, 0)]
  public void TheErrno_OfAKind_IsPosixs(IrIoErrorKind kind, long errno) => Assert.That(PyOsErrors.Errno(kind), Is.EqualTo(errno));

}
