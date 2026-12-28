@EndToEnd @Layer.native
Feature: C++ reads a buffer from an offset while blocks are taken from its front
  A loop that takes block after block from the front of a list moves the rest of the list once, when it is left.
  A list something else in the loop can see is shortened block by block.

  Scenario Outline: A buffer is shortened once
    Given the blocks class with the body "foreach (var b in data) this._buffer.Add(b); while (this._buffer.Count >= 3) { var block = Take(this._buffer, 3); if (block[0] == 9) throw new InvalidOperationException(); this._sum = this._sum * 10 + block[0] + block[2]; }"
    When the blocks class is translated to C++ for "<profile>" and compiled with g++
    Then the blocks C++ contains ".take(3)"
    And the blocks program prints "<text>" for "<data>"

    Examples:
      | profile   | data                | text      |
      | cpp/cpp17 | 1, 2, 3, 4, 5, 6, 7 | 50 1      |
      | cpp/cpp20 | 1, 2                | 0 2       |
      | cpp/cpp23 | 1, 2, 3, 9, 5, 6, 7 | 4 1 threw |

  Scenario: A buffer the loop reads is shortened block by block
    Given the blocks class with the body "foreach (var b in data) this._buffer.Add(b); while (this._buffer.Count >= 3) { var block = Take(this._buffer, 2); this._sum = this._sum * 10 + block[0] + this._buffer[0]; }"
    When the blocks class is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the blocks C++ does not contain ".take("
    And the blocks program prints "48 1" for "1, 2, 3, 4, 5"
