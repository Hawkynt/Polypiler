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

  Scenario Outline: A helper that cuts its argument takes the low word
    Given the JavaScript module of a mixer whose helper cuts products to 64 bits
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the method "cut" of the class takes "long"

    Examples:
      | seed                 | word                |
      | 1                    | 7082911618425721440 |
      | 18446744073709551615 | 6776411728436726847 |

  Scenario: A helper that reads the high half takes a BigInteger
    Given the JavaScript module of a mixer whose helper takes the high half of a product
    When it is translated to JVM bytecode and run by java with 12345678901234567890
    Then java prints 9227663877100385701
    And the method "half" of the class takes "java.math.BigInteger"

  Scenario Outline: The low bytes of a number are taken from a long
    Given the JavaScript module of a helper that adds 8 bytes of a number of BigInt from bit 0 on
    When it is translated to JVM bytecode and run by java with <number>
    Then java prints <sum>
    And the method "bytes" of the class takes "long"

    Examples:
      | number               | sum  |
      | 18446744073709551615 | 2040 |
      | 18446744073709551616 | 0    |
      | -1                   | 2040 |

  Scenario: Bytes that reach above bit 64 are taken from the whole number
    Given the JavaScript module of a helper that adds 8 bytes of a number of BigInt from bit 8 on
    When it is translated to JVM bytecode and run by java with 18446744073709551616
    Then java prints 1
    And the method "bytes" of the class takes "java.math.BigInteger"

  Scenario Outline: An exported mixer is called with words inside of the module
    Given the JavaScript module of a mixer that is exported and called by the module itself
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the method "mix" of the class takes "java.math.BigInteger"
    And the module calls "mix$word", which takes "long"

    Examples:
      | seed                 | word                 |
      | 1                    | 14621070351064441635 |
      | 18446744073709551615 | 15093513248435758501 |

  Scenario: An exported function that needs whole numbers has no copy
    Given the JavaScript module of a factorial whose product is exported
    When it is translated to JVM bytecode and run by java with 25
    Then java prints 15511210043330985984000000
    And no method of the class takes or gives "long"

  Scenario Outline: The working array of a hash is a list of long
    Given the JavaScript module of an exported round over an array of BigInt that a function makes
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the method "round" of the class takes "java.util.ArrayList, java.math.BigInteger"
    And the module calls "round$word", which takes "Words$LongList, long"

    Examples:
      | seed                 | word                 |
      | 1                    | 1119913083244935237  |
      | 18446744073709551615 | 16285166915750357824 |

  Scenario: An array of powers over 64 bits keeps its numbers
    Given the JavaScript module of an array of powers of BigInt
    When it is translated to JVM bytecode and run by java with 12
    Then java prints 26623333280885243904
    And no method of the class takes or gives "long"

  Scenario Outline: The rounds of a hash that is a class take words
    Given the JavaScript module of a hash whose rounds are methods over an array of BigInt
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the module calls "absorb$word", which takes "Hash, long[], long"

    Examples:
      | seed                 | word                 |
      | 1                    | 15882047359672069248 |
      | 18446744073709551615 | 4072478495459529399  |

  Scenario: A method that needs whole numbers has no copy
    Given the JavaScript module of a factorial whose product is a method
    When it is translated to JVM bytecode and run by java with 25
    Then java prints 15511210043330985984000000
    And no method of the class takes or gives "long"

  Scenario: What an exported function gives is cut to 64 bits
    Given the JavaScript module of a power of BigInt that is cut to 64 bits and added to another one
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 1942668892225729070919461906823518906642406839052139521251812409738904403952464298065

  Scenario Outline: The state of a generator is long fields
    Given the JavaScript module of a generator that keeps words of BigInt in the fields "_a" and "_b"
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the class "Generator" has the field "_a" of the type "long"
    And the class "Generator" has the field "_b" of the type "long"

    Examples:
      | seed                 | word                 |
      | 1                    | 49422568765363935    |
      | 18446744073709551615 | 10257702370576209795 |

  Scenario: State of more than 64 bits stays a BigInteger
    Given the JavaScript module of a generator that keeps 128 bits of BigInt in the field "_state"
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 7429705955789131097
    And the class "Generator" has the field "_state" of the type "java.math.BigInteger"

  Scenario Outline: The state array of a generator is an array of long
    Given the JavaScript module of a generator that keeps words of BigInt in an array in the field "_state"
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the class "Generator" has the field "_state" of the type "long[]"

    Examples:
      | seed                 | word                 |
      | 1                    | 14319646468029417066 |
      | 18446744073709551615 | 13466857152552247765 |

  Scenario: A state array that a method gives away stays one of BigInteger
    Given the JavaScript module of a generator whose method gives the array in the field "_state" to its caller
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 14319646468029417066
    And the class "Generator" has the field "_state" of the type "java.math.BigInteger[]"

  Scenario Outline: A seed of at most eight bytes is a word
    Given the JavaScript module of a function that reads at most 8 bytes of a seed as a BigInt
    When it is translated to JVM bytecode and run by java with <length>
    Then java prints <word>
    And no method of the class takes or gives "java.math.BigInteger"

    Examples:
      | length | word                 |
      | 0      | 0                    |
      | 3      | 13346433             |
      | 8      | 9538406401702602369  |
      | 40     | 9538406401702602369  |

  Scenario: A seed of at most nine bytes is none
    Given the JavaScript module of a function that reads at most 9 bytes of a seed as a BigInt
    When it is translated to JVM bytecode and run by java with 9
    Then java prints 3127038154858616825473

  Scenario Outline: A state gathered from at most eight bytes in its field is a long
    Given the JavaScript module of a generator that gathers at most 8 bytes of a seed in the field "_state"
    When it is translated to JVM bytecode and run by java with <length>
    Then java prints <word>
    And the class "Generator" has the field "_state" of the type "long"

    Examples:
      | length | word                |
      | 0      | 0                   |
      | 3      | 8496843             |
      | 8      | 9342378709035409284 |
      | 40     | 9342378709035409284 |

  Scenario: A state gathered from nine bytes stays a BigInteger
    Given the JavaScript module of a generator that gathers at most 9 bytes of a seed in the field "_state"
    When it is translated to JVM bytecode and run by java with 9
    Then java prints 2391648949513064776873
    And the class "Generator" has the field "_state" of the type "java.math.BigInteger"

  Scenario Outline: A state that goes over 64 bits unseen is long fields
    Given the JavaScript module of a xoshiro256+ generator that cuts its state only where it reads it
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the class "Generator" has the field "_s0" of the type "long"
    And the class "Generator" has the field "_s3" of the type "long"

    Examples:
      | seed                 | word                 |
      | 1                    | 17697592215156206031 |
      | 18446744073709551615 | 7322471092352267626  |

  Scenario: A state that is read whole stays BigInteger
    Given the JavaScript module of a xoshiro256+ generator that also compares its state with a number
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 35395184430312412063
    And the class "Generator" has the field "_s0" of the type "java.math.BigInteger"

  Scenario Outline: Both halves of a product of words are computed in long
    Given the JavaScript module of a mixer that folds the 128 bits of a product to 64
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the functions of the module never multiply "java.math.BigInteger"

    Examples:
      | seed                 | word                |
      | 0                    | 2026858450920244745 |
      | 1                    | 3964211563076477804 |
      | 18446744073709551615 | 1724227232997081252 |

  Scenario: A product that is also read whole stays a BigInteger
    Given the JavaScript module of a mixer that keeps the 128 bits of a folded product
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 44634990610540963195007643207544300396
    And the functions of the module multiply "java.math.BigInteger"

  Scenario Outline: A state of 128 bits is two long fields
    Given the JavaScript module of a multiplicative generator with a state of 128 bits
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the class "Generator" has the field "_state$low" of the type "long"
    And the class "Generator" has the field "_state$high" of the type "long"

    Examples:
      | seed                 | word                 |
      | 0                    | 5449462376803079446  |
      | 1                    | 10898924753606158893 |
      | 18446744073709551615 | 16034331578906939815 |

  Scenario: A state of 128 bits that is also read whole stays a BigInteger
    Given the JavaScript module of a multiplicative generator that also gives its whole state
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 201049675608390746620949562143185249102
    And the class "Generator" has the field "_state" of the type "java.math.BigInteger"

  Scenario Outline: A state of 128 bits goes through the calls of its class in two long
    Given the JavaScript module of a generator that hands a state of 128 bits to its methods
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the module calls "_mix$word", which takes "Generator, long, long"
    And the method "next" of the class computes nothing with "java.math.BigInteger"

    Examples:
      | seed                 | word                 |
      | 0                    | 3888478122863274647  |
      | 1                    | 13161434355385648521 |
      | 18446744073709551615 | 515161707311307045   |

  Scenario: A step of 128 bits that is also read whole gives a BigInteger
    Given the JavaScript module of a generator that hands a state of 128 bits to its methods and gives it whole
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 102693267279049286627286892424040668098
    And the class "Generator" has the field "_state" of the type "java.math.BigInteger"

  Scenario Outline: The value of an assignment is a word where it is used
    Given the JavaScript module of a mixer that adds to a word inside of an argument
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the functions of the module never add "java.math.BigInteger"

    Examples:
      | seed                 | word                |
      | 0                    | 788335657517528108  |
      | 1                    | 5390713420680998449 |
      | 18446744073709551615 | 8401058061432623115 |

  Scenario: The value of an assignment that is read whole stays a BigInteger
    Given the JavaScript module of a mixer that gives the whole value of such an addition
    When it is translated to JVM bytecode and run by java with 18446744073709551615
    Then java prints 36893488147419103230
    And the functions of the module add "java.math.BigInteger"

  Scenario Outline: A state that goes over 64 bits and is compared is two long fields
    Given the JavaScript module of a generator that checks its seed word by word
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the class "Generator" has the field "_a$low" of the type "long"
    And the class "Generator" has the field "_a$high" of the type "long"

    Examples:
      | seed                 | word                 |
      | 0                    | 9043746959939492212  |
      | 123456789123456789   | 15394943605524416556 |
      | 18446744073709551615 | 15800573948105643734 |

  Scenario: A state of which a difference is compared stays a BigInteger
    Given the JavaScript module of a generator that checks its seed by a difference
    When it is translated to JVM bytecode and run by java with 123456789123456789
    Then java prints 15394943604305537279
    And the class "Generator" has the field "_a" of the type "java.math.BigInteger"

  Scenario Outline: A word is shifted by any count in a long
    Given the JavaScript module of a mixer that shifts words by any count
    When it is translated to JVM bytecode and run by java with <seed>
    Then java prints <word>
    And the functions of the module never shift "java.math.BigInteger"

    Examples:
      | seed                 | word                 |
      | 0                    | 10268754487202631058 |
      | 1                    | 16775583471760142223 |
      | 18446744073709551615 | 8077784527312680103  |

  Scenario: A number of more bits that is shifted to the right by any count stays a BigInteger
    Given the JavaScript module of a mixer that shifts numbers of 80 bits by any count
    When it is translated to JVM bytecode and run by java with 1
    Then java prints 4483721241545663422
    And the functions of the module shift "java.math.BigInteger"
