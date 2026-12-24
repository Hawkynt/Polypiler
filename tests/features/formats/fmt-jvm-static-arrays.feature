@EndToEnd @Layer.jvm
Feature: Static arrays of a class file
  An array global of the IR is never assigned (#2982): a static array has the value the class initializer lists, or the
  one a method without other effects makes; a class that sets one in any other way is refused, not translated without it.

  Scenario: A table made by a function keeps its elements
    Given a Java class with static arrays made by functions with constant arguments
    When its class file is translated to JVM bytecode and run
    Then the translation returns what java returns

  Scenario Outline: A static array whose value cannot be read is refused
    Given a Java class whose static array TABLE is <value>
    When its class file is translated to JVM bytecode
    Then it is refused with PLY3104 and "<message>"

    Examples:
      | value                         | message                                                                                   |
      | set in a branch               | the value of the static array 'Made.TABLE' cannot be read from the static initializer of the class |
      | set twice                     | the value of the static array 'Made.TABLE' cannot be read from the static initializer of the class |
      | computed in a static block    | the value of the static array 'Made.TABLE' cannot be read from the static initializer of the class |
      | made by a function that reads another | the static array 'Made.TABLE' is made by 'make', which has effects beyond its result |

  Scenario: Every file of an emitted jar can be read after unpacking
    Given a Java class with static arrays made by functions with constant arguments
    When its class file is translated to JVM bytecode and run
    Then the central directory of the jar gives every entry the external attributes 0x81A40000
