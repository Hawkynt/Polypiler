@EndToEnd @Layer.go
Feature: Go backend: streams of bytes
  A stream of bytes is the interface of Go's package io that its capabilities name. The streams of java.io are such
  streams over a file and arrays of bytes; what kotlinc's build of the same source gave is recorded.

  Scenario Outline: The streams of java.io give what kotlinc has recorded
    Given the Kotlin fixture "JavaStreams"
    When it is translated to Go for "<profile>"
    Then every call gives what kotlinc has recorded

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: A file is read, sought and written as a stream
    Given a module that uses a file as a stream in every way
    When it is translated to Go for "<profile>" and run beside the file "five.bin"
    Then it writes "2 4 1 0 255 5 4 " and leaves "copy.bin" with the bytes "020304020304"

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A stream of other values than bytes stays refused
    Given a module that takes a stream of 16-bit integers
    When it is checked for Go
    Then it is refused with PLY2151 and "'stream' cannot be expressed in Go profile 'go1.27'"
