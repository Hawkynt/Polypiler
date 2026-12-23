@Slow @Layer.core
Feature: Perl helpers compile cleanly in C#
  The helpers of Perl's semantics table that refuse a value of no element of the table end in their
  throw (#1781). Nothing follows it, so the C# a Perl sub on a scalar of any kind translates to
  compiles with warnings as errors, where an unreachable return was CS0162.

  Scenario Outline: A sub on a scalar of any kind compiles with warnings as errors
    Given the Perl sub "sub f { my ($x) = @_; return $x + 1; }"
    When it is translated to csharp and compiled with warnings as errors
    Then the compiler reports nothing and f("<text>") returns <sum>

    Examples:
      | text | sum |
      | 12   | 13  |
      |      | 1   |

  Scenario: A reference converted to a number still throws
    Given the Perl sub "sub f { my ($x) = @_; return $x + 1; }"
    When it is translated to csharp and compiled with warnings as errors
    Then f of a reference throws an InvalidCastException with the refusal message
