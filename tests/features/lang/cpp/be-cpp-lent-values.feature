@Layer.native @EndToEnd
Feature: A C++ parameter keeps what it was passed
  C++ passes a string, an array (#3226), a bigint (#3350), an object and a function value (#3578) by reference. The function called
  may give the place they were read from another value, or let go the object or the list that holds the place.

  Scenario Outline: A function replaces what its argument was read from
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++ and compiled with g++
    Then "<function>" gives <value>

    Examples:
      | function   | value |
      | field      | 3     |
      | object     | 41    |
      | array      | 11    |
      | element    | 45    |
      | digits     | 1024  |
      | word       | 7     |
      | node       | 7     |
      | unlinked   | 9     |
      | hooked     | 5     |
      | summed     | 13    |
      | shrunk     | 52    |
      | ended      | 7     |
      | unsigned64 | 7     |

  Scenario: A function that replaces nothing is passed a reference
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++
    Then the header declares "look(const std::string& read)"

  Scenario Outline: A bigint is copied only where the call replaces the place it was read from
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++
    Then the source contains "<definition>"

    Examples:
      | definition                                                                  |
      | static PlyBigInt add_words(const PlyBigInt& a, const PlyBigInt& b) {        |
      | static PlyBigInt clear_first(std::vector<PlyBigInt>& words, PlyBigInt seen) { |

  Scenario Outline: A pointer is copied only where the call replaces the place it was read from
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++
    Then the source contains "<definition>"

    Examples:
      | definition                                                       |
      | static std::int32_t size_of(const std::shared_ptr<Link>& link) { |
      | std::int32_t Chain::replace(std::shared_ptr<Link> seen) {        |

  Scenario Outline: A function that changes a list copies only what the list lets go
    Given the JavaScript functions that replace what they were passed
    When they are translated to C++
    Then the source contains "<definition>"

    Examples:
      | definition                                                                         |
      | double Rows::sum(const std::shared_ptr<std::vector<std::int32_t>>& seen) {         |
      | double Rows::shrink(std::shared_ptr<std::vector<std::int32_t>> seen) {             |
      | std::int32_t LateRows::last(std::shared_ptr<std::vector<std::int32_t>> seen) {     |
