namespace MyBill.Application;

public static class AccountingCalculations
{
    public static decimal RoundMoney(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal LineAmount(decimal quantity, decimal rate, decimal discountPercent = 0m)
    {
        var amount = RoundMoney(quantity * rate);
        var discount = RoundMoney(amount * discountPercent / 100m);
        return RoundMoney(amount - discount);
    }

    public static decimal GstAmount(decimal taxableAmount, decimal gstPercent) =>
        RoundMoney(taxableAmount * gstPercent / 100m);

    public static bool IsBalanced(IEnumerable<(decimal Debit, decimal Credit)> lines)
    {
        var rows = lines.ToList();
        return RoundMoney(rows.Sum(x => x.Debit)) == RoundMoney(rows.Sum(x => x.Credit));
    }

    public static decimal AvailableStock(IEnumerable<(decimal Delta, decimal UnitCost)> movements)
    {
        decimal stock = 0m;
        foreach (var movement in movements)
            stock += movement.Delta;
        return stock;
    }
}
