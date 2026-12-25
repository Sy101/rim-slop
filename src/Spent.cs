using System;
using System.Globalization;
using Verse;

namespace Unwritten;

// What the player's requests to one paid service have used, over all colonies. Kept in the settings and not in a save, because loading an older save doesn't bring the money back.
public sealed class Spent : IExposable
{
    private long since = DateTime.Now.Ticks;
    private double dollars;
    private long read, written, unpriced; // Tokens. Unpriced: those of models without a known price, which are not in the dollars.

    public void Add(Used used)
    {
        read += used.Read;
        written += used.Written;
        if (used.Dollars is { } more) dollars += more;
        else unpriced += used.Read + used.Written;
    }

    public string Text
    {
        get
        {
            string amount = dollars is > 0 and < 0.01 ? "less than $0.01" : string.Create(CultureInfo.InvariantCulture, $"about ${dollars:N2}");
            return $"{Number(read + written)} tokens so far, " + (unpriced == read + written ? "price not known." : $"{amount} (estimate)." + (unpriced > 0 ? $" The price of {Number(unpriced)} of them is not known." : ""));
        }
    }

    public string Details(Service service) =>
        $"All requests to {service.Name} since {new DateTime(since).ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}, in all your colonies: {Number(read)} tokens sent and {Number(written)} written by the AI.\n\n"
        + (unpriced == read + written ? "" : $"The amount is an estimate from the tokens in each answer. The prices come from {(service.Program != null || service.Id == "openrouter" ? service.Name : $"{service.Name}'s website, on {Costs.PricesOf}")}. ")
        + "Requests that ended without an answer are missing, and discounts, free quotas, fees and taxes are not counted. Only your bill is exact.";

    private static string Number(long tokens) => tokens.ToString("N0", CultureInfo.InvariantCulture);

    public void ExposeData()
    {
        Scribe_Values.Look(ref since, "since");
        Scribe_Values.Look(ref dollars, "dollars");
        Scribe_Values.Look(ref read, "read");
        Scribe_Values.Look(ref written, "written");
        Scribe_Values.Look(ref unpriced, "unpriced");
    }
}
