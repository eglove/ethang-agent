from calc import average, total


def check():
    got = average([2, 4, 6])
    assert got == 4, f"average([2, 4, 6]) returned {got}, expected 4"
    assert total([1, 2, 3]) == 6, f"total([1, 2, 3]) returned {total([1, 2, 3])}, expected 6"
    print("all checks passed")


if __name__ == "__main__":
    check()
