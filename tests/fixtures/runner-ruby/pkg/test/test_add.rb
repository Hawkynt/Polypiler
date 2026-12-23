require 'minitest/autorun'
require 'pkg'

# Two tests that pass and one that fails on purpose: 2 + 3 is not 6.
class TestAdd < Minitest::Test
  def test_small = assert_equal(5, Pkg.add(2, 3))
  def test_negative = assert_equal(0, Pkg.add(-1, 1))
  def test_wrong = assert_equal(6, Pkg.add(2, 3))
end
