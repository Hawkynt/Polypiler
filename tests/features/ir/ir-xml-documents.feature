@Layer.core
Feature: XML documents are read as the JDK reads them
  The parse of a text by the interpreter and by the class the C# backend nests (#4862, docs/reference/xml.md): both are
  System.Xml, which reads some documents otherwise than the JDK's parser.

  Scenario: Whitespace beside the root is no node
    Given the text "<!--c-->\n<m/>\n"
    When it is parsed
    Then the document has 2 children

  Scenario: A version that is none fails the parse
    Given the text "<?xml version=\"1.0?\"?><m/>"
    When it is parsed
    Then the document failed

  Scenario: The target of an instruction may have a colon
    Given the text "<?a:b c?><m/>"
    When it is parsed with namespaces
    Then the document has 2 children

  Scenario: The namespace of xml has no other prefix
    Given the text "<m xmlns:p=\"http://www.w3.org/XML/1998/namespace\"/>"
    When it is parsed with namespaces
    Then the document failed

  Scenario: A character outside the charset is one question mark
    Given the text "<m>😀</m>"
    When its bytes in ISO-8859-1 are parsed
    Then the text of the root element is "?"
