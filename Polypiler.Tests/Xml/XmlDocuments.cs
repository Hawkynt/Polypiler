using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Xml;

/// <summary>
/// Documents the interpreter and the C# helper read otherwise than the JDK before #4862, and their neighbours
/// that were right, with what OpenJDK 21's parser makes of each: <c>kind name [value] attributes</c> per node
/// with <c>|</c> between two, or <c>failed</c>.
/// </summary>
internal static class XmlDocuments {

  private const int Plain = IrXml.ExternalEntitiesEmpty, Bound = IrXml.ExternalEntitiesEmpty | IrXml.Namespaces;

  private const string XmlSpace = "http://www.w3.org/XML/1998/namespace", XmlnsSpace = "http://www.w3.org/2000/xmlns/";

  /// <summary>Every document: its text, its options and its tree.</summary>
  public static IEnumerable<TestCaseData> Rows() {
    foreach (var (name, text, options, expected) in _documents)
      yield return new TestCaseData(text, options, expected).SetArgDisplayNames(name);
  }

  private static readonly (string Name, string Text, int Options, string Expected)[] _documents = [
    ("whitespace between", "<!--c-->\n<m/>\n", Plain, "9 #document []|8 #comment [c]|1 m []"),
    ("whitespace in front", "\n\t <m/>", Plain, "9 #document []|1 m []"),
    ("whitespace behind", "<m/>\r\n ", Plain, "9 #document []|1 m []"),
    ("whitespace around a document type", "<?xml version=\"1.0\"?>\n<!DOCTYPE m>\n<m/>", Plain, "9 #document []|10 m []|1 m []"),
    ("whitespace inside is kept", "\n<m> </m>\n", Plain, "9 #document []|1 m []|3 #text [ ]"),
    ("whitespace with namespaces", "\n<m/>\n<!--c-->", Bound, "9 #document []|1 m []|8 #comment [c]"),

    ("version 1.0", "<?xml version=\"1.0\"?><m/>", Plain, "9 #document []|1 m []"),
    ("version 1.0?", "<?xml version=\"1.0?\"?><m/>", Plain, "failed"),
    ("version 1.0 and a space", "<?xml version='1.0 '?><m/>", Plain, "failed"),
    ("version 1.00", "<?xml version=\"1.00\"?><m/>", Plain, "failed"),
    ("version of nothing", "<?xml version=\"\"?><m/>", Plain, "failed"),
    ("version 1.0? with namespaces", "<?xml version=\"1.0?\" encoding=\"UTF-8\"?><m/>", Bound, "failed"),

    ("an instruction with a colon", "<?a:b c?><m/>", Bound, "9 #document []|7 a:b [c]|1 m []"),
    ("an instruction with a colon, without namespaces", "<?a:b c?><m/>", Plain, "9 #document []|7 a:b [c]|1 m []"),
    ("an instruction with a colon inside", "<m><?a:b c?></m>", Bound, "9 #document []|1 m []|7 a:b [c]"),

    ("the namespace of xml for another prefix", $"<m xmlns:p=\"{XmlSpace}\"/>", Bound, "failed"),
    ("the namespace of xml for another prefix, without namespaces", $"<m xmlns:p=\"{XmlSpace}\"/>", Plain, $"9 #document []|1 m [] xmlns:p=[{XmlSpace}]"),
    ("the namespace of xml for its own prefix", $"<m xmlns:xml=\"{XmlSpace}\"/>", Bound, $"9 #document []|1 m [] xmlns:xml=[{XmlSpace}]"),
    ("another namespace for xml", "<m xmlns:xml=\"u\"/>", Bound, "failed"),
    ("the namespace of xml as the default", $"<m xmlns=\"{XmlSpace}\"/>", Bound, "failed"),
    ("the namespace of xmlns as the default", $"<m xmlns=\"{XmlnsSpace}\"/>", Bound, "failed"),
    ("the namespace of xmlns for a prefix", $"<m xmlns:p=\"{XmlnsSpace}\"/>", Bound, "failed"),
    ("the prefix xmlns declared", "<m xmlns:xmlns=\"u\"/>", Bound, "failed"),
    ("the prefix xmlns of an element", "<xmlns:a xmlns:a=\"u\"/>", Bound, "failed"),
    ("a prefix of no namespace", "<m xmlns:p=\"\"/>", Bound, "failed"),
    ("the default of no namespace", "<m xmlns=\"\"/>", Bound, "9 #document []|1 m [] xmlns=[]"),
    ("a namespace the DTD gives", "<!DOCTYPE m [<!ATTLIST m xmlns:p CDATA \"u\">]><m><p:n/></m>", Bound, "9 #document []|10 m []|1 m [] xmlns:p=[u]|1 p:n []"),
    ("a prefix behind the element that declares it", "<m><n xmlns:p=\"u\"/><p:n/></m>", Bound, "failed"),
    ("a prefix of an element further out", "<m xmlns:p=\"u\"><n><p:o/></n></m>", Bound, "9 #document []|1 m [] xmlns:p=[u]|1 n []|1 p:o []"),
    ("the prefix xml", "<m xml:lang=\"de\"/>", Bound, "9 #document []|1 m [] xml:lang=[de]"),
    ("another value of xml:space", "<m xml:space=\"x\"/>", Bound, "9 #document []|1 m [] xml:space=[x]"),
    ("one attribute by two prefixes", "<m p:x=\"1\" q:x=\"2\" xmlns:p=\"u\" xmlns:q=\"u\"/>", Bound, "failed"),
    ("two attributes by two prefixes", "<m p:x=\"1\" q:x=\"2\" xmlns:p=\"u\" xmlns:q=\"v\"/>", Bound, "9 #document []|1 m [] p:x=[1] q:x=[2] xmlns:p=[u] xmlns:q=[v]"),
    ("one attribute by a prefix bound anew", "<m xmlns:p=\"v\"><n p:x=\"1\" q:x=\"2\" xmlns:p=\"u\" xmlns:q=\"u\"/></m>", Bound, "failed"),
    ("an attribute with a prefix and one without", "<m p:x=\"1\" x=\"2\" xmlns:p=\"u\"/>", Bound, "9 #document []|1 m [] p:x=[1] x=[2] xmlns:p=[u]"),
    ("an unbound prefix of an attribute", "<m p:x=\"1\"/>", Bound, "failed"),
    ("a colon in front", "<:a :b=\"1\"/>", Bound, "9 #document []|1 :a [] :b=[1]"),
    ("two colons in front", "<::a/>", Bound, "failed"),
    ("two colons", "<p:a:b xmlns:p=\"u\"/>", Bound, "failed"),
    ("nothing behind the colon", "<p: xmlns:p=\"u\"/>", Bound, "failed"),
    ("a digit behind the colon", "<p:1 xmlns:p=\"u\"/>", Bound, "failed"),
    ("an attribute with nothing behind the colon", "<m p:=\"1\" xmlns:p=\"u\"/>", Bound, "failed")
  ];

}
