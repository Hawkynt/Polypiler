@Slow @Layer.core
Feature: A Perl sub that reads its @_ as a list
  Perl passes every argument of a call in @_ (#1765). A sub that reads @_ beyond its unpacking takes
  that list as its one parameter. The list holds the one type every caller passes, and scalars of any
  kind only where a call mixes types.

  Scenario Outline: The arguments reach the sub's @_ and the C# runs as perl does
    Given the Perl subs "<subs>" with contract "f.return: i32"
    When they are translated to csharp and compiled
    Then the @_ of <sub> is a "<list>" and f() returns <result>

    Examples:
      | subs                                                                                          | sub | list          | result |
      | sub _n { my ($a) = @_; return scalar(@_); } sub f { return _n(1, 2, 3); }                     | _n  | list<i32>     | 3      |
      | sub _d { my ($a, $b) = @_; return defined($b) ? scalar(@_) : 0; } sub f { return _d(1) + 2 * _d(1, 2); } | _d  | list<i32>     | 4      |
      | sub _s { my $a = shift; return scalar(@_) + $a; } sub f { return _s(10, 1, 2); }              | _s  | list<i32>     | 12     |
      | sub _m { return scalar(@_); } sub f { return _m(1, 'a') + _m(2); }                            | _m  | list<variant> | 3      |
