@EndToEnd @Layer.jvm
Feature: Long texts on the JVM
  A constant of a class file holds at most 65,535 bytes of text (JVMS §4.4.7, #3029): a longer text is joined once
  from several constants, and a name over the limit is refused.

  Scenario Outline: A long text loads unchanged
    Given a module with a text constant of <count> characters, character i being U+0061 plus i modulo 26
    When it is translated to JVM bytecode and run by java
    Then java read the text as written

    Examples:
      | count  |
      | 65535  |
      | 65536  |
      | 524288 |

  Scenario: A name over the limit of the JVM is refused
    Given a module with a function whose name has 65536 characters
    When it is translated to JVM bytecode
    Then it is refused with PLY3150 and "a name of a class file holds 65535"
