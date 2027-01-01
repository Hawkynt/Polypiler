@Layer.pyperl
Feature: Storage references in Python

  The scenarios of "Storage references" against CPython, which the pinned Python of the layer pyperl
  runs, with the accessor box.

  @EndToEnd
  Scenario Outline: A C# method that takes its parameters by reference runs in Python as the C# compiler built it
    Given the prototype fixture "references/<fixture>"
    When it is translated to python
    Then every call has the outcome of the compiled fixture

    Examples:
      | fixture           |
      | StorageReferences |
      | SpanElements      |

  @EndToEnd
  Scenario Outline: A perl foreach writes the elements of its array in Python
    Given the Perl sub "<sub>"
    When it is translated to python
    Then f gives "<result>"

    Examples:
      | sub                                                                                               | result  |
      | sub f { my @a = (1, 2, 3, 4); $_ *= 2 for @a; return "@a"; }                                     | 2 4 6 8 |
      | sub f { my @b = (5, 6, 7); for my $x (@b) { $x += 1; next if $x == 7; $x *= 10; } return "@b"; } | 60 7 80 |
