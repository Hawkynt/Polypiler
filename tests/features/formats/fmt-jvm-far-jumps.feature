@EndToEnd @Layer.jvm
Feature: Far jumps on the JVM
  The offset of a jump has 16 bits (JVMS §6.5, #2988): a jump over more than 32,767 bytes is written with goto_w,
  a conditional one as the opposite condition over a goto_w.

  Scenario: A loop with a body of 40000 bytes runs
    Given a module with a loop of 3 rounds over a body of 40000 bytes of code
    When it is translated to JVM bytecode and run by java
    Then java prints what the interpreter gives

  Scenario: A method over the limit of the JVM is still refused
    Given a module with a loop of 3 rounds over a body of 70000 bytes of code
    When it is translated to JVM bytecode
    Then it is refused with PLY3150
