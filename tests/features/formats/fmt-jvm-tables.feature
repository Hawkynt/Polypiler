@EndToEnd @Layer.jvm
Feature: Constant tables on the JVM
  A method of the JVM holds at most 65,535 bytes of code (JVMS §4.7.3, #2969): a large constant table is decoded
  from string constants when the class loads, and a method over the limit is refused.

  Scenario Outline: A large table loads with its elements
    Given a module with a constant table of <count> elements of type <type>, element i being i * 2654435761 in that width
    When it is translated to JVM bytecode and run by java
    Then java read every element as written

    Examples:
      | type | count |
      | u8   | 70000 |
      | i32  | 20000 |
      | u64  | 10000 |

  Scenario: A method over the limit of the JVM is refused
    Given a module with a function of 70000 bytes of code
    When it is translated to JVM bytecode
    Then it is refused with PLY3150 and "a method of the JVM holds 65535"

  Scenario: Large initial values of variables load
    Given a module with an array variable of 20000 i32 constants and two list variables of 2500 pairs each
    When it is translated to JVM bytecode and run by java
    Then java read every element as written

  Scenario: One initial value over the limit of the JVM is refused
    Given a module with a list variable of 9000 pairs
    When it is translated to JVM bytecode
    Then it is refused with PLY3150 and "a method of the JVM holds 65535"
