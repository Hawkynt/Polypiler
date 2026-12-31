@EndToEnd @Layer.go
Feature: Go backend: iterators that next steps
  An iterator Python steps with next is a cursor, a coroutine of the package iter; a loop goes on where a step left it.
  What the package gives is what CPython gives.

  Scenario: Every call gives what CPython gives
    Given the Python functions that step iterators and raise built-in exceptions
    When they are translated to Go for "go1.27"
    Then every call gives what CPython gives

  Scenario: Go has no coroutine below 1.23
    Given the Python functions that step iterators and raise built-in exceptions
    When they are translated to Go for "go1.22"
    Then the translation is refused with "PLY2151"

  Scenario: An exception of the library is no class of the package
    Given the Python source "def f(n: int) -> int:\n    raise ValueError('x')\n"
    When they are translated to Go for "go1.27"
    Then the package does not contain "struct {"
