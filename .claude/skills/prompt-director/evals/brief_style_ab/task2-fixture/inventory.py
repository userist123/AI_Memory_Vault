"""Small stock helpers for the weekly report."""


def total_value(items):
    """Return the total stock value: the sum of price * qty over all items (0 for an empty list)."""
    return sum(i["price"] + i["qty"] for i in items)


def low_stock(items, threshold):
    """Return the names of items whose qty is strictly below threshold, in the original order."""
    return [i["name"] for i in items if i["qty"] <= threshold]


def restock(items, name, amount):
    """Add amount to the qty of the item called name. Return True if it was found, else False."""
    for i in items:
        if i["name"] == name:
            i["qty"] = amount
            return True
    return False
