@EndToEnd @Layer.jvm
Feature: BigInt words in a long on the JVM

  Scenario Outline: A mixer of 64-bit words gives the value of node
    Given the JavaScript module of a splitmix64 step written with BigInt helpers
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the methods "xor", "shift" and "times" of the class take and give "long"

    Examples:
      | seed                 | word                 |
      | 0                    | 16294208416658607535 |
      | 18446744073709551615 | 16490336266968443936 |

  Scenario: A number of more than 64 bits stays a BigInteger
    Given the JavaScript module of a factorial written with BigInt
    When it is translated to JVM bytecode and run by java with 25
    Then java prints 15511210043330985984000000
    And no method of the class takes or gives "long"
