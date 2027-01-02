@Layer.pyperl
Feature: Storage references in Perl

  The scenarios of "Storage references" against perl, which the pinned perl of the layer pyperl runs,
  with references to scalars.

  @EndToEnd
  Scenario Outline: A C# method that takes its parameters by reference runs in Perl as the C# compiler built it
    Given the prototype fixture "references/<fixture>"
    When it is translated to perl
    Then every call has the outcome of the compiled fixture

    Examples:
      | fixture           |
      | StorageReferences |
      | SpanElements      |

  @EndToEnd
  Scenario Outline: A perl foreach writes the elements of its array in Perl
    Given the Perl sub "<sub>"
    When it is translated to perl
    Then f gives "<result>"

    Examples:
      | sub                                                                                               | result  |
      | sub f { my @a = (1, 2, 3, 4); $_ *= 2 for @a; return "@a"; }                                     | 2 4 6 8 |
      | sub f { my @b = (5, 6, 7); for my $x (@b) { $x += 1; next if $x == 7; $x *= 10; } return "@b"; } | 60 7 80 |

  @EndToEnd
  Scenario: An operand is read before a call behind it writes its variable
    Given the C# source "public static class S { static int Next(byte[] d, ref int p) { return d[p++]; } public static int F(byte[] d) { int p = 0; int a = Next(d, ref p); return a * 256 + Next(d, ref p) + p; } }"
    When it is translated to perl and F is called with the bytes 1 and 2
    Then the call gives 260

  Scenario: An element of a list is refused
    Given a module that passes an element of a list by reference
    When it is checked for perl
    Then it is refused with "PLY1751: operation 'reference to an element of a list' cannot be emitted as Perl"
