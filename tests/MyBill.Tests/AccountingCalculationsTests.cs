using MyBill.Application;
using Xunit;

namespace MyBill.Tests;

public class AccountingCalculationsTests
{
    [Fact]
    public void LineAmount_AppliesDiscountAndRound()
    {
        Assert.Equal(950m, AccountingCalculations.LineAmount(10m, 100m, 5m));
    }

    [Fact]
    public void GstAmount_ReturnsRoundedTax()
    {
        Assert.Equal(171m, AccountingCalculations.GstAmount(950m, 18m));
    }

    [Fact]
    public void BalancedJournalMatchesDebitsAndCredits()
    {
        Assert.True(AccountingCalculations.IsBalanced(
            [(1180m, 0m), (0m, 1000m), (0m, 180m)]));
    }

    [Fact]
    public void AvailableStockCannotBeNegativeCalculation()
    {
        Assert.Equal(15m, AccountingCalculations.AvailableStock(
            [(20m, 100m), (-5m, 100m)]));
    }
}
