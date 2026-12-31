@EndToEnd @Layer.go
Feature: Go backend: the files of the host
  A program opens, reads and writes its files and changes its directories as ADR 0010 defines it, where Go's os
  reads bytes and opens a directory as well. What CPython did with the same steps is recorded.

  Scenario Outline: A program does with its files what CPython did
    Given the program of every scenario of the host files
    When they are translated to Go for "<profile>" and run in a directory of their own each
    Then each wrote what CPython wrote and left the files CPython left

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A file as a stream stays refused
    Given a module that opens a file as a stream
    When it is checked for Go
    Then it is refused with PLY2151 and "'stream' cannot be expressed in Go profile 'go1.27'"
