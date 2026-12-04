import unittest

from stats import average, total


class StatsTests(unittest.TestCase):
    def test_average(self):
        self.assertEqual(average([2, 4]), 3)

    def test_total(self):
        self.assertEqual(total([1, 2]), 3)

    def test_average_of_nothing_is_zero(self):
        self.assertEqual(average([]), 0)


if __name__ == "__main__":
    unittest.main()
