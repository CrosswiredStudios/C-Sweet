using CSweet.Contracts.Analytics;
using CSweet.Contracts.Llm;

namespace CSweet.UI.Services;

public static class InferenceCostDisplay
{
    public static string Usd(decimal value) => value is > 0 and < 0.000001m ? "<$0.000001" : "$" + value.ToString("#,##0.00####");
    public static string Range(decimal low, decimal high) => low == high ? Usd(low) : $"{Usd(low)} – {Usd(high)}";
    public static string Total(InferenceCostSummary cost) =>
        cost.PricedCalls == 0 ? (cost.UnpricedCalls == 0 ? "No calls" : "Cost unavailable") :
        cost.UnpricedCalls == 0 ? Range(cost.LowUsd, cost.HighUsd) : $"{Range(cost.LowUsd, cost.HighUsd)} · {cost.UnpricedCalls:N0} unpriced";
    public static InferenceCostSummary Combine(IEnumerable<InferenceCostSummary> costs)
    {
        var items = costs.ToList();
        return new(items.Sum(x => x.LowUsd), items.Sum(x => x.HighUsd), items.Sum(x => x.PricedCalls), items.Sum(x => x.UnpricedCalls));
    }
    public static string Rate(ModelListPrice? price) => price is null ? "No listed text rate" :
        $"{Usd(price.InputUsdPerMillion)} input · {Usd(price.OutputUsdPerMillion)} output" +
        (price.CachedInputUsdPerMillion is decimal cache ? $" · {Usd(cache)} cached input" : "") +
        (price.Conditional ? " · rates vary by usage or billing terms" : "");
}
