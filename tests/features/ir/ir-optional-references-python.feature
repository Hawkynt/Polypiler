@Layer.pyperl
Feature: Optional references in Python

  The Perl scenario of "Optional references" against CPython, which the pinned Python of the layer
  pyperl runs.

  @EndToEnd
  Scenario: A Perl sub returning a hash reference or undef is typed in Python
    Given the Perl sub "sub f { my ($n) = @_; return if $n < 0; my %m = (a => 1); return \%m; }" with contract "f.n: i32"
    When it is translated to python
    Then f's result type is "optional<map<str, i32, insertion>>"
    And f(-1) gives the target's none and f(1)->{a} gives 1
