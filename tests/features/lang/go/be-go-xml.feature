@EndToEnd @Layer.go
Feature: Go backend: XML documents
  The parse of a text and the reads of its tree (#4861, docs/reference/xml.md). Go's encoding/xml gives a CDATA section
  as text and reads no declaration of a DTD, so the package gets a parser of its own, which reads a document as the
  JDK's does.

  Scenario: A document has the tree the JDK makes of it
    Given the functions that write the tree of a document
    When they are translated to Go for "go1.27"
    Then every recorded document has the tree of the JDK or fails as there

  Scenario: The oldest profile reads the same documents
    Given the functions that write the tree of a document
    When they are translated to Go for "go1.18"
    Then every recorded document has the tree of the JDK or fails as there

  Scenario: The bytes of a text are read in the encoding they declare
    Given the functions that write the tree of a document
    When they are translated to Go for "go1.27"
    Then every charset, declaration and mark gives what the interpreter gives
    And "TreeOfBytes" of "<m>😀</m>" in charset 5 is "(9 #document [](1 m [](3 #text [?])))"

  Scenario: The Kotlin fixture of XML
    Given the Kotlin fixture "JavaXml"
    When it is translated to Go for "go1.27"
    Then every call gives what kotlinc has recorded

  Scenario: What is outside of the tree
    Given the functions that write the tree of a document
    When they are translated to Go for "go1.27"
    Then the index -1 and the index 2 of "<m a='1' b='2'>x<n/></m>" are out of range, and 0 and 1 are not
    And the charset 0 and the charset 7 are arguments out of range
    And only the document has no parent

  Scenario: Entities that multiply end in a failed parse
    Given the functions that write the tree of a document
    When they are translated to Go for "go1.27"
    Then 5 levels of entities give a text of 100000 characters
    And 8 levels of entities fail the parse
