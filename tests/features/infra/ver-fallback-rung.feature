@Layer.core
Feature: Fallback rung and evidence class in the manifest

  Scenario: A C# translation of a C# function is native
    Given the prototype fixture Adler32.cs
    When it is translated to csharp net10.0
    Then the manifest gives every function fallbackRung "native"
    And the end-to-end boundary has evidenceClass "tested"

  Scenario: A helper-backed operation is synthesized
    Given a method using RotateLeft translated to javascript es5 where selection chose the helper
    When the manifest is written
    Then the function's fallbackRung is "synthesized"

  Scenario: A manifest without the fields is refused by the schema
    Given a manifest fixture without fallbackRung
    When it is validated against the schema
    Then validation fails naming "fallbackRung"
