using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Xml;

/// <summary>
/// The parse of <see cref="IrIntrinsicOp.XmlParseEncoded"/> (#2746): the bytes of a text in one of the six
/// charsets every JDK has, read back as the JDK's parser reads them. The expected outcomes are the JDK's,
/// captured in <c>tests/fixtures/xml/encodings.jdk.txt</c> and <c>more.jdk.txt</c> with the program that
/// made them; where the two differ the test says so.
/// </summary>
[TestFixture]
public sealed class XmlEncodingTests {

  private static readonly string Captures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "xml");

  private static readonly Dictionary<string, int> _charsets = new(StringComparer.Ordinal) {
    ["UTF-8"] = IrXml.Utf8, ["UTF-16"] = IrXml.Utf16, ["UTF-16BE"] = IrXml.Utf16BigEndian, ["UTF-16LE"] = IrXml.Utf16LittleEndian,
    ["ISO-8859-1"] = IrXml.Latin1, ["US-ASCII"] = IrXml.Ascii
  };

  /// <summary>The lines of a capture after its program.</summary>
  private static IEnumerable<string> Captured(string name)
    => File.ReadAllLines(Path.Combine(Captures, name)).Where(line => line.Length > 0 && !line.StartsWith('#'));

  /// <summary>The cases of the matrix: charset, declaration, mark and body, with the JDK's outcome.</summary>
  public static IEnumerable<TestCaseData> Matrix()
    => Captured("encodings.jdk.txt").Select(line => Regex.Match(line, "^(\\S+) \\[(.*)\\] bom=(true|false) (.*) => (.*)$"))
      .Select(match => new TestCaseData(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value == "true", Unescaped(match.Groups[4].Value), match.Groups[5].Value));

  private static string Unescaped(string text) => Regex.Replace(text, "\\\\u([0-9a-f]{4})", match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber)).ToString());

  private static string Escaped(string text)
    => string.Concat(text.Select(character => character is < ' ' or > '~' ? $"\\u{(int)character:x4}" : character.ToString()));

  /// <summary>The outcome of the parse as the capture writes it: the text of the root element, or the exception.</summary>
  private static string Outcome(string text, int charset, int options = 0) {
    var document = XmlRuntime.ParseEncoded(text, charset, options);
    if (document.Refused.Length > 0)
      return "java.io.UnsupportedEncodingException";

    if (document.Failed)
      return "SAXParseException";

    var root = document.Root.Children.Single(node => node.Kind == IrXml.Element);
    return "text " + Escaped(string.Concat(root.Children.Select(node => node.Value)));
  }

  [TestCaseSource(nameof(Matrix))]
  public void EveryCharsetDeclarationAndMark_IsReadAsTheJdkReadsIt(string charset, string declaration, bool mark, string body, string expected) {
    var head = declaration.Length == 0 ? "" : $"<?xml version=\"1.0\" encoding=\"{declaration}\"?>";
    var outcome = Outcome((mark ? "\uFEFF" : "") + head + body, _charsets[charset]);
    // windows-1252, which the JDK decodes or fails on, is outside the six: a named error, never a text of another
    // reading - where the declaration is read at all: a mark ISO-8859-1 and US-ASCII write as '?', or the second mark
    // of UTF-16, comes before it, and the parse fails as it does in the JDK.
    var hidden = mark && charset is "ISO-8859-1" or "US-ASCII" or "UTF-16";
    Assert.That(outcome, Is.EqualTo(declaration == "windows-1252" && !hidden ? "java.io.UnsupportedEncodingException" : expected));
  }

  [Test]
  public void TheMatrix_HoldsEveryCharsetDeclarationAndMark()
    => Assert.That(Matrix().Count(), Is.EqualTo(6 * 10 * 2 * 2));

  [Test]
  public void AnUnknownEncoding_IsRefusedByItsName() {
    var document = XmlRuntime.ParseEncoded("<?xml version='1.0' encoding='windows-1252'?><m/>", IrXml.Utf8, 0);
    Assert.That((document.Failed, document.Refused, document.Root.Children.Count), Is.EqualTo((true, "windows-1252", 0)));
  }

  [Test]
  public void AKnownEncoding_RefusesNothing()
    => Assert.That(XmlRuntime.ParseEncoded("<m/>", IrXml.Utf8, 0).Refused, Is.Empty);

  /// <summary>The lines of <c>more.jdk.txt</c> that start with a word, with the rest of each.</summary>
  private static Dictionary<string, string> More(string word)
    => Captured("more.jdk.txt").Where(line => line.StartsWith(word + " ", StringComparison.Ordinal))
      .Select(line => line[(word.Length + 1)..].Split(' ', 2)).ToDictionary(parts => parts[0], parts => parts[1]);

  [TestCase("UTF-8")]
  [TestCase("UTF-16")]
  [TestCase("UTF-16LE")]
  [TestCase("ISO-8859-1")]
  [TestCase("US-ASCII")]
  public void ALoneSurrogate_IsWrittenAsTheJdksEncoderWritesIt(string charset) {
    var expected = More("surrogate")[charset];
    Assert.That(Outcome("<m>a\uD800b</m>", _charsets[charset]), Is.EqualTo(expected.StartsWith("org.xml.sax.") ? "SAXParseException" : "text " + expected));
  }

  /// <summary>A character outside the charset is one <c>?</c>, also where it is a surrogate pair, as the JDK's encoders write it (#4862).</summary>
  [TestCase("\U00010000", IrXml.Latin1, "?")]
  [TestCase("\U0001F600", IrXml.Latin1, "?")]
  [TestCase("\U0010FFFF", IrXml.Ascii, "?")]
  [TestCase("a\U0001F600\U0001F600b", IrXml.Ascii, "a??b")]
  [TestCase("\uFFFD", IrXml.Latin1, "?")]
  [TestCase("\u00FF", IrXml.Latin1, "\\u00ff")]
  [TestCase("\u00FF", IrXml.Ascii, "?")]
  [TestCase("\U0001F600", IrXml.Utf8, "\\ud83d\\ude00")]
  [TestCase("\U0001F600", IrXml.Utf16, "\\ud83d\\ude00")]
  public void ACharacterOutsideTheCharset_IsOneQuestionMark(string body, int charset, string expected) {
    var head = charset == IrXml.Latin1 ? "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" : "";
    Assert.That(Outcome($"{head}<m>{body}</m>", charset), Is.EqualTo("text " + expected));
  }

  /// <summary>Halves of pairs, which are malformed for the encoder, are a <c>?</c> each.</summary>
  [Test]
  public void LoneSurrogatesAroundAPair_AreAQuestionMarkEach()
    => Assert.That(Outcome("<m>\uD800\U0001F600\uDC00</m>", IrXml.Ascii), Is.EqualTo("text ???"));

  [TestCase("utf-16le")]
  [TestCase("Utf-16")]
  [TestCase("iso-8859-1")]
  [TestCase("us-ascii")]
  [TestCase("UTF8")]
  [TestCase("latin1")]
  [TestCase("ASCII")]
  public void TheNameOfAnEncoding_IsReadWhateverItsCase_AndItsAliasesWithIt(string name) {
    var charset = name.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase) ? IrXml.Utf16LittleEndian : IrXml.Utf8;
    Assert.That(Outcome($"<?xml version=\"1.0\" encoding=\"{name}\"?><m>a</m>", charset), Is.EqualTo("text " + More("case")[name]));
  }

  [TestCase("foo")]
  [TestCase("UTF-16")]
  [TestCase("windows-1252")]
  [TestCase("ISO-8859-1")]
  public void TheDeclarationOfAText_IsIgnored(string name) {
    var document = XmlRuntime.Parse($"<?xml version=\"1.0\" encoding=\"{name}\"?><m>\u00e9</m>", 0);
    Assert.That("\\u00" + ((int)document.Root.Children[0].Children[0].Value[0]).ToString("x2"), Is.EqualTo(More("reader")[name]));
  }

  [Test]
  public void ADocumentType_FailsTheParse_WhereItIsRefused() {
    Assert.That(Captured("more.jdk.txt"), Is.SupersetOf(new[] { "doctype org.xml.sax.SAXParseException", "nodoctype m", "cleared m" }));
    Assert.That(XmlRuntime.Parse("<!DOCTYPE m><m/>", IrXml.DoctypeRefused).Failed, Is.True);
    Assert.That(XmlRuntime.Parse("<m/>", IrXml.DoctypeRefused).Failed, Is.False);
    Assert.That(XmlRuntime.Parse("<!DOCTYPE m><m/>", 0).Failed, Is.False);
  }

  [TestCase(0)]
  [TestCase(7)]
  public void ACharsetOutsideTheSix_Traps(int charset)
    => Assert.That(() => XmlRuntime.ParseEncoded("<m/>", charset, 0), Throws.TypeOf<IrTrapException>());

}
