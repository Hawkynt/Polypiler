@Slow @Layer.core
Feature: Insertion-ordered maps in public C# signatures
  An insertion-ordered map that loses keys is the nested class KeyedSlots on the .NET Framework
  profiles and wherever a loop removes from it. A public function may take or return one, so the
  class is public (#1791); the comparers no signature names stay private.

  Scenario: A public function taking an insertion-ordered map compiles
    Given the Perl fixture "constructs.pl"
    When it is translated to csharp
    Then the C# compiler reports nothing
    And KeyedSlots is a public nested class

  Scenario: Comparers no signature names stay private
    Given a module with a set of f64 for net2.0
    When it is translated to csharp
    Then FloatKeys is a private nested class
