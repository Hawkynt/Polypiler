using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using NUnit.Framework;

namespace Polypiler.Tests.Backends;

/// <summary>
/// The helper texts of the backends are C# raw strings, which keep the line ends of the file they stand in
/// (#4802): a build of a checkout with CRLF would write other code than one with LF. Every string literal of
/// every backend is read from its assembly, so a new backend or helper is covered without being named here.
/// </summary>
[TestFixture]
public sealed class HelperLineEndTests {

  private static IEnumerable<string> Backends
    => Directory.EnumerateFiles(AppContext.BaseDirectory, "Polypiler.Core.Backends.*.dll").Select(path => Path.GetFileNameWithoutExtension(path)).Order(StringComparer.Ordinal);

  /// <summary>Whether a text holds a CR as a source file's line end leaves it: before an LF that more text follows. A line end a backend writes by itself, <c>"\r\n"</c>, ends its literal.</summary>
  private static bool HasCheckoutLineEnd(string text) {
    var at = text.IndexOf("\r\n", StringComparison.Ordinal);
    return at >= 0 && at + 2 < text.Length;
  }

  private static List<string> Literals(string assembly) {
    using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, assembly + ".dll"));
    using var file = new PEReader(stream);
    var reader = file.GetMetadataReader();
    var literals = new List<string>();
    for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
      literals.Add(reader.GetUserString(handle));
    return literals;
  }

  [Test]
  public void TheBackends_AreFound()
    => Assert.That(Backends, Has.Member("Polypiler.Core.Backends.Go").And.Member("Polypiler.Core.Backends.CSharp").And.Member("Polypiler.Core.Backends.Cpp"));

  [Test]
  public void TheLiteralsOfABackend_HoldItsHelpers()
    => Assert.That(Literals("Polypiler.Core.Backends.Go"), Has.Some.Contains("type plyHashMap[").And.Some.Contains("func plyHashInt8("));

  [TestCaseSource(nameof(Backends))]
  public void NoTextOfABackend_HasTheLineEndsOfItsCheckout(string backend)
    => Assert.That(Literals(backend).Where(HasCheckoutLineEnd), Is.Empty, "a helper text has CRLF line ends: the sources were checked out without the rule '*.cs text eol=lf' of .gitattributes");

  [TestCase("a\r\nb", true)]
  [TestCase("\r\nb", true)]
  [TestCase("a\r\n\r\n", true)]
  [TestCase("a\nb\n", false)]
  [TestCase("a\r\n", false)]
  [TestCase("\r\n", false)]
  [TestCase("\r", false)]
  [TestCase("", false)]
  public void ALineEndOfTheCheckout_IsOneWithTextBehindIt(string text, bool expected)
    => Assert.That(HasCheckoutLineEnd(text), Is.EqualTo(expected));

}
