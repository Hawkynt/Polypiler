using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Python;

/// <summary>
/// A module written back as Python raises and catches Python's own <c>struct.error</c> (#2016): under
/// the pinned CPython every call does what the original does.
/// </summary>
[TestFixture, Layer("pyperl")]
[Category("EndToEnd")]
public sealed class PythonStructErrorRoundTripTests {

  private const string Source = "import struct\n\n\n"
    + "def unpack(n: int) -> str:\n    try:\n        return str(struct.unpack('<i', bytes(n))[0])\n    except struct.error as e:\n        return 'error: ' + str(e)\n\n\n"
    + "def pack(n: int) -> str:\n    try:\n        if n < 0:\n            raise ValueError('negative')\n        return str(struct.pack('<B', n)[0])\n"
    + "    except (struct.error, ValueError) as e:\n        return 'caught: ' + str(e)\n\n\n"
    + "def raised(n: int) -> int:\n    if n > 1:\n        raise struct.error('too big')\n    return n\n";

  [Test, RequiresToolchain("python")]
  public void WrittenBack_RunsAsTheOriginalInCPython() {
    var translated = PythonFixtures.Translate(PythonSnippet.Module(Source));
    var directory = Directory.CreateTempSubdirectory("polypiler-struct-error-").FullName;
    try {
      var original = Path.Combine(directory, "original.py");
      var written = Path.Combine(directory, "written.py");
      File.WriteAllText(original, Source);
      File.WriteAllText(written, translated.Source);
      PythonCall[] calls = [new("unpack", [2L]), new("unpack", [4L]), new("pack", [-1L]), new("pack", [7L]), new("pack", [300L]), new("raised", [1L]), new("raised", [2L])];
      var expected = PythonOracle.Outcomes(original, calls);
      var actual = PythonOracle.Outcomes(written, [.. calls.Select(call => call with { Function = translated.Names![call.Function] })]);
      Assert.That(actual, Is.EqualTo(expected));
      Assert.That(expected[^1], Does.Contain("error"));
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
