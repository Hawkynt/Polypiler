// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The class a generated class nests for the XML of the IR (#2746): <see cref="Tree"/>, a parsed document
/// and its nodes, as <c>Polypiler.Core.IR.XmlRuntime</c> computes them for the interpreter - <c>System.Xml</c>
/// set up as the JDK's parser reads a document, the DTD's defaults of attributes applied and its types of
/// attributes normalised, entities expanded, whitespace kept, no external entity fetched, and adjacent text
/// one node. A node is made once, so that a node read twice is the same object.
/// </summary>
public static class CSharpXml {

  /// <summary>The name of <see cref="Tree"/>.</summary>
  public const string TreeName = "XmlTree";

  /// <summary>The parsed document and its nodes, against .NET Framework 4.0's <c>System.Xml</c>.</summary>
  public const string Tree = """
    public sealed class XmlTree {

      public bool Failed;

      public string Refused = "";

      public Node Root;

      public sealed class Node {

        public XmlTree Document;

        public Node Parent;

        public int Kind;

        public string Name;

        public string Value;

        public readonly global::System.Collections.Generic.List<Node> Children = new global::System.Collections.Generic.List<Node>();

        public readonly global::System.Collections.Generic.List<string> AttributeNames = new global::System.Collections.Generic.List<string>();

        public readonly global::System.Collections.Generic.List<string> AttributeValues = new global::System.Collections.Generic.List<string>();

        public Node(XmlTree document, Node parent, int kind, string name, string value) {
          Document = document;
          Parent = parent;
          Kind = kind;
          Name = name;
          Value = value;
        }

        public int AttributeCount {
          get { return AttributeNames.Count; }
        }

        public Node Child(int index) {
          if (index < 0 || index >= Children.Count) {
            throw new global::System.IndexOutOfRangeException();
          }
          return Children[index];
        }

        public string AttributeName(int index) {
          if (index < 0 || index >= AttributeNames.Count) {
            throw new global::System.IndexOutOfRangeException();
          }
          return AttributeNames[index];
        }

        public string AttributeValue(int index) {
          if (index < 0 || index >= AttributeValues.Count) {
            throw new global::System.IndexOutOfRangeException();
          }
          return AttributeValues[index];
        }

      }

      private sealed class EmptyResolver : global::System.Xml.XmlResolver {

        public override global::System.Net.ICredentials Credentials {
          set { }
        }

        public override object GetEntity(global::System.Uri absoluteUri, string role, global::System.Type ofObjectToReturn) {
          return new global::System.IO.MemoryStream();
        }

      }

      private sealed class RefusingResolver : global::System.Xml.XmlResolver {

        public override global::System.Net.ICredentials Credentials {
          set { }
        }

        public override object GetEntity(global::System.Uri absoluteUri, string role, global::System.Type ofObjectToReturn) {
          throw new global::System.Xml.XmlException("an external entity is not read");
        }

      }

      public static XmlTree Parse(string text, int options) {
        XmlTree tree = new XmlTree();
        tree.Root = new Node(tree, null, 9, "#document", "");
        global::System.Xml.XmlDocument document;
        try {
          document = Load(text, options);
        } catch (global::System.Xml.XmlException) {
          tree.Failed = true;
          return tree;
        } catch (global::System.ArgumentException) {
          // XmlDocument's refusal of a version such as "1.0?"
          tree.Failed = true;
          return tree;
        }
        global::System.Xml.XmlDeclaration declaration = document.FirstChild as global::System.Xml.XmlDeclaration;
        if (declaration != null && declaration.Version != "1.0") {
          tree.Failed = true;
          return tree;
        }
        Copy(document, tree.Root);
        if ((options & 1) != 0 && !AreBound(tree.Root, new global::System.Collections.Generic.List<string>())) {
          tree.Failed = true;
          tree.Root = new Node(tree, null, 9, "#document", "");
        }
        return tree;
      }

      private const string XmlSpace = "http://www.w3.org/XML/1998/namespace";

      private const string XmlnsSpace = "http://www.w3.org/2000/xmlns/";

      // The scope holds each prefix with its namespace behind it.
      private static bool AreBound(Node parent, global::System.Collections.Generic.List<string> scope) {
        foreach (Node node in parent.Children) {
          int outer = scope.Count;
          if (node.Kind == 1 && !(IsBound(node, scope) && AreBound(node, scope))) {
            return false;
          }
          scope.RemoveRange(outer, scope.Count - outer);
        }
        return true;
      }

      private static bool IsBound(Node node, global::System.Collections.Generic.List<string> scope) {
        for (int i = 0; i < node.AttributeNames.Count; i++) {
          string name = node.AttributeNames[i];
          string value = node.AttributeValues[i];
          if (name == "xmlns" && (value == XmlSpace || value == XmlnsSpace)) {
            return false;
          }
          if (!name.StartsWith("xmlns:", global::System.StringComparison.Ordinal)) {
            continue;
          }
          string prefix = name.Substring(6);
          if (!IsLocal(prefix) || prefix == "xmlns" || value.Length == 0 || value == XmlnsSpace || (prefix == "xml") != (value == XmlSpace)) {
            return false;
          }
          scope.Add(prefix);
          scope.Add(value);
        }
        if (SpaceOf(node.Name, scope) == null) {
          return false;
        }
        global::System.Collections.Generic.HashSet<string> seen = new global::System.Collections.Generic.HashSet<string>();
        foreach (string name in node.AttributeNames) {
          int colon = name.IndexOf(':');
          if (colon < 0 || name.StartsWith("xmlns:", global::System.StringComparison.Ordinal)) {
            continue;
          }
          string space = SpaceOf(name, scope);
          if (space == null || !seen.Add(name.Substring(colon + 1) + ":" + space)) {
            return false;
          }
        }
        return true;
      }

      private static string SpaceOf(string name, global::System.Collections.Generic.List<string> scope) {
        int colon = name.IndexOf(':');
        // A name that starts with its only colon has no prefix for the JDK's parser.
        if (colon < 0 || colon == 0 && name.LastIndexOf(':') == 0) {
          return "";
        }
        if (!IsLocal(name.Substring(colon + 1))) {
          return null;
        }
        string prefix = name.Substring(0, colon);
        if (prefix == "xml") {
          return XmlSpace;
        }
        for (int i = scope.Count - 2; i >= 0; i -= 2) {
          if (scope[i] == prefix) {
            return scope[i + 1];
          }
        }
        return null;
      }

      private static bool IsLocal(string name) {
        return name.Length > 0 && global::System.Xml.XmlConvert.IsStartNCNameChar(name[0]) && name.IndexOf(':') < 0;
      }

      public static XmlTree ParseEncoded(string text, int charset, int options) {
        string refused;
        string decoded = Decoded(Encoded(text, charset), out refused);
        if (decoded != null) {
          return Parse(decoded, options);
        }
        XmlTree tree = new XmlTree();
        tree.Root = new Node(tree, null, 9, "#document", "");
        tree.Failed = true;
        tree.Refused = refused ?? "";
        return tree;
      }

      private static byte[] In(int page, string replacement, string text) {
        return global::System.Text.Encoding.GetEncoding(page, new global::System.Text.EncoderReplacementFallback(replacement), global::System.Text.DecoderFallback.ExceptionFallback).GetBytes(text);
      }

      // A surrogate pair is one character, for which the fallback would write its replacement twice.
      private static string Single(string text) {
        return global::System.Text.RegularExpressions.Regex.Replace(text, "[\\uD800-\\uDBFF][\\uDC00-\\uDFFF]", "?");
      }

      private static byte[] Encoded(string text, int charset) {
        switch (charset) {
          case 1:
            return In(65001, "?", text);
          case 2:
            byte[] body = In(1201, "\uFFFD", text);
            byte[] marked = new byte[body.Length + 2];
            marked[0] = 0xFE;
            marked[1] = 0xFF;
            global::System.Array.Copy(body, 0, marked, 2, body.Length);
            return marked;
          case 3:
            return In(1201, "\uFFFD", text);
          case 4:
            return In(1200, "\uFFFD", text);
          case 5:
            return In(28591, "?", Single(text));
          case 6:
            return In(20127, "?", Single(text));
          default:
            throw new global::System.ArgumentException("The charset is none of the six.");
        }
      }

      private static int Named(string name) {
        switch (name.ToUpperInvariant()) {
          case "UTF-8":
          case "UTF8":
            return 65001;
          case "UTF-16":
            return -1;
          case "UTF-16BE":
            return 1201;
          case "UTF-16LE":
            return 1200;
          case "ISO-8859-1":
          case "LATIN1":
            return 28591;
          case "US-ASCII":
          case "ASCII":
            return 20127;
          default:
            return 0;
        }
      }

      private static bool Starts(byte[] bytes, params int[] head) {
        if (bytes.Length < head.Length) {
          return false;
        }
        for (int i = 0; i < head.Length; i++) {
          if (bytes[i] != head[i]) {
            return false;
          }
        }
        return true;
      }

      private static string Decoded(byte[] bytes, out string refused) {
        refused = null;
        int found = 65001;
        int start = 0;
        if (Starts(bytes, 0xEF, 0xBB, 0xBF)) {
          start = 3;
        } else if (Starts(bytes, 0xFE, 0xFF)) {
          found = 1201;
          start = 2;
        } else if (Starts(bytes, 0xFF, 0xFE)) {
          found = 1200;
          start = 2;
        } else if (Starts(bytes, 0x00, 0x3C, 0x00, 0x3F)) {
          found = 1201;
        } else if (Starts(bytes, 0x3C, 0x00, 0x3F, 0x00)) {
          found = 1200;
        }
        bool wide = found != 65001;
        string head = global::System.Text.Encoding.GetEncoding(wide ? found : 28591, global::System.Text.EncoderFallback.ReplacementFallback, global::System.Text.DecoderFallback.ReplacementFallback)
          .GetString(bytes, start, global::System.Math.Min(bytes.Length - start, 400));
        global::System.Text.RegularExpressions.Match declared = global::System.Text.RegularExpressions.Regex.Match(head, "^<\\?xml\\s[^>]*?encoding\\s*=\\s*([\"'])([^\"']*)\\1");
        int page = found;
        if (declared.Success) {
          string name = declared.Groups[2].Value;
          int named = Named(name);
          if (named == 0) {
            refused = name;
            return null;
          }
          bool wideName = named == -1 || named == 1201 || named == 1200;
          if (wide ? named != -1 && named != found : wideName) {
            return null;
          }
          page = wide ? found : named;
        }
        try {
          return global::System.Text.Encoding.GetEncoding(page, global::System.Text.EncoderFallback.ExceptionFallback, global::System.Text.DecoderFallback.ExceptionFallback).GetString(bytes, start, bytes.Length - start);
        } catch (global::System.Text.DecoderFallbackException) {
          return null;
        }
      }

      private static global::System.Xml.XmlDocument Load(string text, int options) {
        global::System.Xml.XmlResolver resolver = (options & 2) != 0 ? (global::System.Xml.XmlResolver)new EmptyResolver() : new RefusingResolver();
        global::System.Xml.DtdProcessing dtd = (options & 4) != 0 ? global::System.Xml.DtdProcessing.Prohibit : global::System.Xml.DtdProcessing.Parse;
        global::System.Xml.XmlTextReader source = new global::System.Xml.XmlTextReader(new global::System.IO.StringReader(text));
        try {
          source.Namespaces = false;
          source.DtdProcessing = dtd;
          source.XmlResolver = resolver;
          source.WhitespaceHandling = global::System.Xml.WhitespaceHandling.All;
          source.EntityHandling = global::System.Xml.EntityHandling.ExpandEntities;
          source.Normalization = true;
          global::System.Xml.XmlReaderSettings settings = new global::System.Xml.XmlReaderSettings();
          settings.DtdProcessing = dtd;
          settings.ValidationType = global::System.Xml.ValidationType.DTD;
          settings.XmlResolver = resolver;
          settings.ValidationEventHandler += delegate(object sender, global::System.Xml.Schema.ValidationEventArgs e) { };
          global::System.Xml.XmlReader reader = global::System.Xml.XmlReader.Create(source, settings);
          try {
            global::System.Xml.XmlDocument document = new global::System.Xml.XmlDocument();
            document.PreserveWhitespace = true;
            document.XmlResolver = resolver;
            document.Load(reader);
            return document;
          } finally {
            reader.Close();
          }
        } finally {
          source.Close();
        }
      }

      private static void Copy(global::System.Xml.XmlNode from, Node into) {
        foreach (global::System.Xml.XmlNode child in from.ChildNodes) {
          int kind = KindOf(child);
          if (kind == 0 || kind == 3 && into.Kind == 9) {
            continue;
          }
          if (kind == 3 && into.Children.Count > 0 && into.Children[into.Children.Count - 1].Kind == 3) {
            into.Children[into.Children.Count - 1].Value += child.Value;
            continue;
          }
          string name = kind == 3 ? "#text" : kind == 4 ? "#cdata-section" : kind == 8 ? "#comment" : child.Name;
          Node node = new Node(into.Document, into, kind, name, child.Value ?? "");
          into.Children.Add(node);
          global::System.Xml.XmlElement element = child as global::System.Xml.XmlElement;
          if (element != null) {
            foreach (global::System.Xml.XmlAttribute attribute in element.Attributes) {
              node.AttributeNames.Add(attribute.Name);
              node.AttributeValues.Add(attribute.Value);
            }
            Copy(child, node);
          }
        }
      }

      private static int KindOf(global::System.Xml.XmlNode node) {
        switch (node.NodeType) {
          case global::System.Xml.XmlNodeType.Element:
            return 1;
          case global::System.Xml.XmlNodeType.Text:
          case global::System.Xml.XmlNodeType.Whitespace:
          case global::System.Xml.XmlNodeType.SignificantWhitespace:
            return 3;
          case global::System.Xml.XmlNodeType.CDATA:
            return 4;
          case global::System.Xml.XmlNodeType.ProcessingInstruction:
            return 7;
          case global::System.Xml.XmlNodeType.Comment:
            return 8;
          case global::System.Xml.XmlNodeType.DocumentType:
            return 10;
          default:
            return 0;
        }
      }

    }
    """;

}
