// The program that made trees.jdk.txt (#4861), written for this repository: java Trees.java > trees.jdk.txt
import java.io.StringReader;
import javax.xml.parsers.DocumentBuilderFactory;
import org.w3c.dom.Node;
import org.xml.sax.InputSource;
import org.xml.sax.SAXException;

public class Trees {
  static final String[] DOCUMENTS = {
    // Every kind of node, and what stands beside the root.
    "2<m>\n <t a=\"1\"> Heat &amp; &#x41;x</t><!--c--><?pi d?><![CDATA[z<]]>q\n</m>", "2<?xml version=\"1.0\"?>\n<!--c-->\n<?p  x ?>\n<!DOCTYPE m>\n<m/>\n<!--d-->\n<?q?>\n", "2<m/>", "2<m></m >", "2<m  />",
    "2<m><![CDATA[]]></m>", "2<m>a<![CDATA[b]]>c<![CDATA[ ]]]]></m>", "2<m><!----><!-- a-b --></m>", "2<a><b><c/>1</b>2<b/></a>", "2<m>a\r\nb\rc\n\n</m>", "2<m>\uD83D\uDE00&#x1F600;\u20AC</m>", "2<m> </m>",
    "2<m>]] > ]&gt;'\"</m>", "2<m>&lt;&gt;&amp;&apos;&quot;&#9;&#10;&#13;</m>",
    // The XML declaration.
    "2<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><m/>", "2<?xml version = \"1.0\"\n?><m/>", "2<?xml version=\"1.0\" encoding=\"foo\"?><m/>", "2<?xml version=\"1.0\"encoding=\"UTF-8\"?><m/>", "2<?xml encoding=\"UTF-8\"?><m/>",
    "2<?xml version=\"1.0\" standalone=\"maybe\"?><m/>", "2<?xml version=\"1.0\" standalone=\"no\" encoding=\"UTF-8\"?><m/>", "2<?xml version=\"1.0?\"?><m/>", "2<?xml version=\"1.0\"><m/>", "2 <?xml version=\"1.0\"?><m/>", "2<m><?XML d?></m>", "2<?xml-style a?><m/>", "2<?xml?><m/>",
    // Names.
    "2<\u00E9/>", "2<a\u00B7/>", "2<\u00B7a/>", "2<_.-1/>", "2<-a/>", "2<1/>", "2<a\u00D7/>", "2<\u0E01\u0E31/>", "2<:/>", "2<a::b/>", "2< m/>", "2<m><?1 x?></m>", "2<m><? x?></m>",
    // Attributes.
    "2<m a=\"x\ty\nz\r\nw\" b=\"&#9;&#10;&#13;\"/>", "2<m a='\"' b=\"'\"/>", "2<m a = \"1\"\n/>", "2<m a=\"1\"b=\"2\"/>", "2<m a=\"1\" a=\"2\"/>", "2<m a=\"<\"/>", "2<m a=\"&lt;&#60;&quot;\"/>", "2<m a=1/>", "2<m a/>", "2<m a=\"1/>", "2<m a=\"  x  y \"/>", "2<m a=\"&\"/>", "2<m a=\"\"/>",
    // What is no document.
    "2", "2 ", "2<!--c-->", "2<m>", "2<m", "2</m>", "2<m></n>", "2<m><n></m></n>", "2<m/><n/>", "2<m/>x", "2x<m/>", "2<m/>&amp;", "2<m>a]]>b</m>", "2<m><!--a--b--></m>", "2<m><!--a---></m>", "2<m><![CDATA[a]></m>", "2<m><![cdata[a]]></m>", "2<m>a\u0001b</m>", "2\uFEFF<m/>",
    "2<m>\uFFFE</m>", "2<m><?p?</m>", "2<m><?p/x?></m>", "2<m/><![CDATA[x]]>", "2<m><!DOCTYPE m></m>", "2<m/><!DOCTYPE m>", "2<!DOCTYPE m><!DOCTYPE m><m/>",
    // References to characters.
    "2<m>&#0;</m>", "2<m>&#xD7FF;&#xE000;&#xFFFD;&#x10FFFF;</m>", "2<m>&#xD800;</m>", "2<m>&#xFFFE;</m>", "2<m>&#x110000;</m>", "2<m>&#99999999999999999999;</m>", "2<m>&#x1f;</m>", "2<m>&#x0=2f;</m>", "2<m>&#;</m>", "2<m>&#x;</m>", "2<m>&#x41</m>", "2<m>&#A;</m>", "2<m>&#X41;</m>", "2<m>&amp</m>", "2<m>& </m>", "2<m>&#x4a;&#074;</m>",
    // Entities.
    "2<!DOCTYPE m [<!ENTITY e \"EE\">]><m>a&e;b</m>", "2<!DOCTYPE m [<!ENTITY e \"\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"a\"><!ENTITY e \"b\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"x<b c='1'>y</b>z\">]><m>a&e;b</m>", "2<!DOCTYPE m [<!ENTITY e \"<b>\">]><m>&e;</b></m>",
    "2<!DOCTYPE m [<!ENTITY e \"</m><m>\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"&f;\"><!ENTITY f \"1&g;2\"><!ENTITY g '&#38;#38;'>]><m>&e;&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"&f;\"><!ENTITY f \"&e;\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"&f;\"><!ENTITY f \"&e;\">]><m/>", "2<m>&e;</m>",
    "2<!DOCTYPE m [<!ENTITY e \"&#60;b/>\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY e \"&#38;lt;\">]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY lt \"&#38;#60;\">]><m>&lt;</m>", "2<!DOCTYPE m [<!ENTITY e \"a\tb<\">]><m/>", "2<!DOCTYPE m [<!ENTITY e \"a\tb\">]><m a=\"&e;\"/>", "2<!DOCTYPE m [<!ENTITY e \"<\">]><m a=\"&e;\"/>",
    "2<!DOCTYPE m [<!ENTITY e \"&f;\"><!ENTITY f \"1&g;2\"><!ENTITY g '&#38;#38;'>]><m a=\"&e;\"/>", "2<!DOCTYPE m [<!ENTITY e \"&e;\">]><m a=\"&e;\"/>", "2<!DOCTYPE m [<!ENTITY e \"%p;\">]><m/>", "2<!DOCTYPE m [<!ENTITY e \"100%\">]><m/>", "2<!DOCTYPE m [<!ENTITY e \"a & b\">]><m/>", "2<!DOCTYPE m [<!ENTITY e>]><m/>", "2<!DOCTYPE m [<!ENTITY e \"<![CDATA[&]]><!--c--><?p q?>\">]><m>&e;</m>",
    // Entities outside of the document, and what is none of them.
    "2<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>", "0<!DOCTYPE m SYSTEM \"http://example.invalid/x.dtd\"><m/>", "2<!DOCTYPE m PUBLIC \"-//A//B\" 'u' [ ] ><m/>", "2<!DOCTYPE m PUBLIC \"p\"><m/>", "2<!DOCTYPE m PUBLIC \"{\" \"u\"><m/>", "2<!DOCTYPE m SYSTEM\"u\"><m/>", "2<!DOCTYPE m PUBLIC \"p\"\"u\"><m/>",
    "2<!DOCTYPE m [<!ENTITY e SYSTEM \"u\">]><m>a&e;b</m>", "0<!DOCTYPE m [<!ENTITY e SYSTEM \"u\">]><m>a&e;b</m>", "0<!DOCTYPE m [<!ENTITY e SYSTEM \"u\">]><m/>", "2<!DOCTYPE m [<!ENTITY e SYSTEM \"u\">]><m a=\"&e;\"/>", "2<!DOCTYPE m [<!ENTITY e SYSTEM \"u\" NDATA n>]><m/>", "2<!DOCTYPE m [<!ENTITY e SYSTEM \"u\" NDATA n>]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY % e SYSTEM \"u\" NDATA n>]><m/>",
    // Entities of the DTD.
    "2<!DOCTYPE m [<!ENTITY % p \"<!ENTITY e 'PE'>\"> %p; ]><m>&e;</m>", "2<!DOCTYPE m [<!ENTITY % p \"\">%p;%p;]><m/>", "2<!DOCTYPE m [<!ENTITY % p \"<!ENTITY\">%p;]><m/>", "2<!DOCTYPE m [<!ENTITY % p \"&#37;p;\">%p;]><m/>", "2<!DOCTYPE m [<!ENTITY % p SYSTEM \"u\">%p;]><m/>", "0<!DOCTYPE m [<!ENTITY % p SYSTEM \"u\">%p;]><m/>", "0<!DOCTYPE m [<!ENTITY % p SYSTEM \"u\">]><m/>", "2<!DOCTYPE m [<!ENTITY % p \"EMPTY\"><!ELEMENT m %p;>]><m/>",
    // Attributes of the DTD.
    "2<!DOCTYPE m [<!ATTLIST m d CDATA \"dv\" f (x|y) \"y\">]><m a=\"1\"/>", "2<!DOCTYPE m [<!ATTLIST m t NMTOKENS #IMPLIED>]><m t=\"  a   b \"/>", "2<!DOCTYPE m [<!ATTLIST m t CDATA #IMPLIED>]><m t=\"  a   b \"/>", "2<!DOCTYPE m [<!ATTLIST m d CDATA \"1\"><!ATTLIST m d CDATA \"2\" e CDATA \"3\">]><m/>", "2<!DOCTYPE m [<!ATTLIST m d CDATA \"1\">]><m d=\"2\"/>",
    "2<!DOCTYPE m [<!ATTLIST m d ID #REQUIRED e IDREF #IMPLIED f IDREFS #IMPLIED g ENTITY #IMPLIED h ENTITIES #IMPLIED i NMTOKEN \" x \">]><m/>", "2<!DOCTYPE m [<!ATTLIST m d NOTATION (n|o) 'n' e ( 1 | -a ) #FIXED '1'>]><m/>", "2<!DOCTYPE m [<!ATTLIST m d FOO #IMPLIED>]><m/>", "2<!DOCTYPE m [<!ATTLIST m d (a,b) #IMPLIED>]><m/>", "2<!DOCTYPE m [<!ATTLIST m d () #IMPLIED>]><m/>",
    "2<!DOCTYPE m [<!ATTLIST m d CDATA>]><m/>", "2<!DOCTYPE m [<!ATTLIST m d CDATA #FIXED\"x\">]><m/>", "2<!DOCTYPE m [<!ATTLIST m d NOTATION(n) #IMPLIED>]><m/>", "2<!DOCTYPE m [<!ATTLIST m d CDATA \"<\">]><m/>", "2<!DOCTYPE m [<!ENTITY e 'v w'><!ATTLIST m d CDATA \"&e;&#10;\">]><m/>", "2<!DOCTYPE m [<!ATTLIST m>]><m/>", "2<!DOCTYPE m [<!ATTLIST>]><m/>", "2<!DOCTYPE m [<!ATTLIST n d CDATA 'x'>]><m><n/></m>",
    // Elements and notations of the DTD.
    "2<!DOCTYPE m [<!ELEMENT m EMPTY><!ELEMENT n ANY><!ELEMENT o (#PCDATA)><!ELEMENT p (#PCDATA)*><!ELEMENT q (#PCDATA | a | b )*>]><m>x</m>", "2<!DOCTYPE m [<!ELEMENT m (a)><!ELEMENT n ( a , b? , (c|d)+ )*><!ELEMENT o ((a|b),c*)>]><m/>", "2<!DOCTYPE m [<!ELEMENT m (#PCDATA|a)>]><m/>", "2<!DOCTYPE m [<!ELEMENT m ((#PCDATA))>]><m/>", "2<!DOCTYPE m [<!ELEMENT m (a|b,c)>]><m/>",
    "2<!DOCTYPE m [<!ELEMENT m ()>]><m/>", "2<!DOCTYPE m [<!ELEMENT m (a>]><m/>", "2<!DOCTYPE m [<!ELEMENT m (a) +>]><m/>", "2<!DOCTYPE m [<!ELEMENT m>]><m/>", "2<!DOCTYPE m [<!ELEMENT m foo>]><m/>", "2<!DOCTYPE m [<!NOTATION n SYSTEM 'u'><!NOTATION o PUBLIC 'p'><!NOTATION q PUBLIC 'p' 'u' >]><m/>", "2<!DOCTYPE m [<!NOTATION n>]><m/>",
    "2<!DOCTYPE m [<!--c--><?p x?> ]><m/>", "2<!DOCTYPE m [<!FOO>]><m/>", "2<!DOCTYPE m [x]><m/>", "2<!DOCTYPE m [<!ELEMENT m ANY]><m/>", "2<!DOCTYPE><m/>", "2<!DOCTYPE m", "2<!DOCTYPE m [", "2<!DOCTYPEm><m/>", "4<!DOCTYPE m><m/>", "4<m/>",
    // Namespaces.
    "2<a:b x:y='1'/>", "3<a:b>x</a:b>", "3<m a:x=\"1\"/>", "3<a:b xmlns:a=\"urn:a\">x</a:b>", "3<m xmlns:a=\"u\"><a:b/></m>", "3<m><n xmlns:a=\"u\"/><a:b/></m>", "3<a:b:c xmlns:a=\"u\"/>", "3<a: xmlns:a=\"u\"/>", "3<a:1 xmlns:a=\"u\"/>", "3<m xml:lang=\"de\"/>", "3<m xmlns:a=\"\"/>", "3<m xmlns=\"\"/>", "3<m xmlns=\"u\"/>",
    "3<m a:x=\"1\" b:x=\"2\" xmlns:a=\"u\" xmlns:b=\"u\"/>", "3<m a:x=\"1\" b:x=\"2\" xmlns:a=\"u\" xmlns:b=\"v\"/>", "3<m a:x=\"1\" x=\"2\" xmlns:a=\"u\"/>", "3<m xmlns:xmlns=\"u\"/>", "3<m xmlns:xml=\"u\"/>", "3<m xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"/>", "3<m xmlns:a=\"http://www.w3.org/XML/1998/namespace\"/>",
    "3<m xmlns:a=\"http://www.w3.org/2000/xmlns/\"/>", "3<m xmlns=\"http://www.w3.org/2000/xmlns/\"/>", "3<m xmlns=\"http://www.w3.org/XML/1998/namespace\"/>", "3<xmlns:a/>", "3<!DOCTYPE m [<!ATTLIST m xmlns:a CDATA 'u'>]><m><a:b/></m>", "3<?a:b c?><m/>", "3<m a:x=\"1\" xmlns:a=\"u\"><n a:x=\"2\" xmlns:a=\"v\"/></m>"
  };

  static String escaped(String text) {
    var out = new StringBuilder();
    for (char c : text.toCharArray())
      out.append(c < ' ' || c > '~' || c == '\\' ? String.format("\\u%04x", (int) c) : String.valueOf(c));
    return out.toString();
  }

  static String tree(Node node) {
    var value = node.getNodeValue();
    var out = new StringBuilder("(" + node.getNodeType() + " " + node.getNodeName() + " [" + (value == null ? "" : value) + "]");
    var attributes = node.getAttributes();
    for (int i = 0; attributes != null && i < attributes.getLength(); i++)
      out.append(" " + attributes.item(i).getNodeName() + "=[" + attributes.item(i).getNodeValue() + "]");
    for (var child = node.getFirstChild(); child != null; child = child.getNextSibling())
      out.append(tree(child));
    return out.append(")").toString();
  }

  public static void main(String[] args) throws Exception {
    for (var document : DOCUMENTS) {
      int options = document.charAt(0) - '0';
      var factory = DocumentBuilderFactory.newInstance();
      factory.setNamespaceAware((options & 1) != 0);
      factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", (options & 4) != 0);
      var builder = factory.newDocumentBuilder();
      builder.setErrorHandler(null);
      builder.setEntityResolver((id, system) -> {
        if ((options & 2) == 0)
          throw new SAXException("outside of the document");
        return new InputSource(new StringReader(""));
      });
      String outcome;
      try {
        outcome = escaped(tree(builder.parse(new InputSource(new StringReader(document.substring(1))))));
      } catch (SAXException exception) {
        outcome = "failed";
      }
      System.out.println(options + " " + escaped(document.substring(1)) + " => " + outcome);
    }
  }
}
