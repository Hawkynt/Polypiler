@Layer.core
Feature: Storage references

  A parameter passed by ref, out or in, and perl's foreach variable bound to each element, written to
  each target: C# with real references, JavaScript with the accessor box. Every outcome is the one the
  C# compiler's build of the fixture gives, or perl's.

  @EndToEnd
  Scenario Outline: A C# method that takes its parameters by reference runs as the C# compiler built it
    Given the prototype fixture "references/<fixture>"
    When it is translated to <target>
    Then every call has the outcome of the compiled fixture

    Examples:
      | fixture           | target     |
      | StorageReferences | csharp     |
      | StorageReferences | javascript |
      | SpanElements      | csharp     |
      | SpanElements      | javascript |

  @EndToEnd
  Scenario Outline: A perl foreach writes the elements of its array
    Given the Perl sub "<sub>"
    When it is translated to <target>
    Then f gives "<result>"

    Examples:
      | target     | sub                                                                                               | result   |
      | csharp     | sub f { my @a = (1, 2, 3, 4); $_ *= 2 for @a; return "@a"; }                                     | 2 4 6 8  |
      | javascript | sub f { my @a = (1, 2, 3, 4); $_ *= 2 for @a; return "@a"; }                                     | 2 4 6 8  |
      | csharp     | sub f { my @b = (5, 6, 7); for my $x (@b) { $x += 1; next if $x == 7; $x *= 10; } return "@b"; } | 60 7 80  |
      | javascript | sub f { my @b = (5, 6, 7); for my $x (@b) { $x += 1; next if $x == 7; $x *= 10; } return "@b"; } | 60 7 80  |
