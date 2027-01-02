using System.Collections;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-xml-documents.feature</c> (#4862): a text parsed by the interpreter and by
/// the class of the generated C#, and every claim made of both.
/// </summary>
[Binding, Scope(Feature = "XML documents are read as the JDK reads them")]
public sealed class XmlDocumentSteps {

  private string _text = "";
  private XmlTreeDocument _interpreted = null!;
  private object _generated = null!;

  [Given("^the text \"(.*)\"$")]
  public void TheText(string text) => this._text = text.Replace("\\n", "\n").Replace("\\\"", "\"");

  [When("^it is parsed$")]
  public void Parse() => this.Parse(IrXml.ExternalEntitiesEmpty);

  [When("^it is parsed with namespaces$")]
  public void ParseWithNamespaces() => this.Parse(IrXml.ExternalEntitiesEmpty | IrXml.Namespaces);

  [When("^its bytes in ISO-8859-1 are parsed$")]
  public void ParseBytes() {
    this._interpreted = XmlRuntime.ParseEncoded(this._text, IrXml.Latin1, 0);
    this._generated = Generated("ParseEncoded", this._text, IrXml.Latin1, 0);
  }

  [Then("^the document has (\\d+) children$")]
  public void HasChildren(int count) {
    Assert.That((this._interpreted.Failed, this._interpreted.Root.Children.Count), Is.EqualTo((false, count)));
    Assert.That((Field(this._generated, "Failed"), Children(Field(this._generated, "Root")).Length), Is.EqualTo((false, count)));
  }

  [Then("^the document failed$")]
  public void Failed() {
    Assert.That((this._interpreted.Failed, this._interpreted.Root.Children.Count), Is.EqualTo((true, 0)));
    Assert.That((Field(this._generated, "Failed"), Children(Field(this._generated, "Root")).Length), Is.EqualTo((true, 0)));
  }

  [Then("^the text of the root element is \"(.*)\"$")]
  public void HasText(string text) {
    Assert.That(this._interpreted.Root.Children.Single().Children.Single().Value, Is.EqualTo(text));
    Assert.That(Field(Children(Children(Field(this._generated, "Root")).Single()).Single(), "Value"), Is.EqualTo(text));
  }

  private void Parse(int options) {
    this._interpreted = XmlRuntime.Parse(this._text, options);
    this._generated = Generated("Parse", this._text, options);
  }

  private static object Generated(string method, params object[] arguments) {
    var compiled = GeneratedCSharp.Compile(CSharpEmitter.Emit(GoXmlCases.Module, CSharpProfile.Net100).Single().Content, checkOverflow: true);
    return compiled.Type(compiled.ClassName + "+" + CSharpXml.TreeName).GetMethod(method)!.Invoke(null, arguments)!;
  }

  private static object Field(object of, string name) => of.GetType().GetField(name)!.GetValue(of)!;

  private static object[] Children(object node) => [.. ((IEnumerable)Field(node, "Children")).Cast<object>()];

}
