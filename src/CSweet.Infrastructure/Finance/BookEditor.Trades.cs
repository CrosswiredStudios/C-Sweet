using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CSweet.Contracts.Core;
using Microsoft.VisualBasic.FileIO;

namespace CSweet.Infrastructure.Finance;

internal sealed partial class BookEditor
{
    // Preview and confirm run the same validation against a detached revision. Only a
    // confirmed command reaches SaveBook, so a bad row discards the entire batch.
    public TradePreview ImportTrades()
    {
        if (string.IsNullOrWhiteSpace(c.Csv) || c.Csv.Length > 3_000_000)
            throw Invalid("Choose a brokerage CSV up to 3 MB.");
        using var reader = new TextFieldParser(new StringReader(c.Csv.TrimStart('\uFEFF')));
        reader.SetDelimiters(",");
        var originalCount = data.Journal.Count;
        var reversed = data.Journal.Where(j => j.Reverses.HasValue).Select(j => j.Reverses!.Value).ToHashSet();
        int knownCount = 0, reversedCount = 0, line = 1;
        var from = DateOnly.MaxValue;
        var to = DateOnly.MinValue;
        var symbols = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>();
        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        try
        {
            if (reader.ReadFields() is not ["Date","Symbol","Currency","Action","Units","Amount","Lot","Reference","CashAccount","Unit"])
                throw Invalid("Use Date,Symbol,Currency,Action,Units,Amount,Lot,Reference,CashAccount,Unit.");
            while (!reader.EndOfData)
            {
                if (++line > 2001) throw Invalid("Split imports into batches of up to 2,000 trades.");
                if (reader.ReadFields() is not [var date,var symbol,var code,var side,var units,var amount,var lot,var reference,var cash,var scope] ||
                    !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
                    !decimal.TryParse(units, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity) ||
                    quantity is <=0 or >1_000_000_000_000m ||
                    !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var total) ||
                    code != currency || side is not ("Buy" or "Sell") || (side == "Buy") != (lot.Length == 0))
                    throw Invalid("Check the date, currency, action, quantity, amount and purchase lot.");
                // References must be stable and unique within the cash account, including across years.
                string Key(string id) => Hash(Required(cash) + "\n" + Required(id,128));
                var key = Key(reference);
                if (!seen.Add(key)) throw Invalid("The file repeats a trade reference.");
                string? unit = scope.Length == 0 ? null : Required(scope);
                var name = Required(symbol,40);
                var fingerprint = Hash(FormattableString.Invariant($"{date}\n{name}\n{side}\n{quantity:G29}\n{total:G29}\n{lot}\n{unit}"));
                from = day < from ? day : from;
                to = day > to ? day : to;
                symbols.Add(name);
                if (data.ImportedTrades.TryGetValue(key, out var previous))
                {
                    if (previous.Fingerprint != fingerprint)
                        throw Invalid("A recorded trade changed. Check the original and use a new reference for a correction.");
                    knownCount++;
                    if (reversed.Contains(previous.Entry)) reversedCount++;
                    continue;
                }
                Guid? target = null;
                if (side == "Sell")
                {
                    if (!data.ImportedTrades.TryGetValue(Key(lot), out var purchase))
                        throw Invalid("Include the purchase first or use a previously imported purchase reference.");
                    target = purchase.Entry;
                }
                var entry = new BookChange(c.Revision,Guid.NewGuid(),side=="Buy"?"buy":"sell",
                    day,name,total,cash,unit,Target:target,Quantity:quantity);
                new BookEditor(data,entry,currency,actor,today).Apply();
                data.ImportedTrades.Add(key,new(entry.RequestId,fingerprint));
            }
        }
        catch (MalformedLineException) { throw Invalid($"Check quoted fields near row {line}."); }
        catch (ArgumentException e) { throw Invalid($"Brokerage CSV row {line} · {e.Message}"); }
        if (line == 1) throw Invalid("No trades found.");
        var lines = data.Journal.Skip(originalCount).SelectMany(j => j.Lines).ToArray();
        var cashNames = data.Accounts.Where(a => a.Cash).Select(a => a.Name).ToHashSet();
        return new(data.Journal.Count-originalCount,knownCount,reversedCount,
            lines.Where(l => cashNames.Contains(l.Account)).Sum(l => l.Debit-l.Credit),
            lines.Where(l => l.Account=="Realized gains").Sum(l => l.Credit-l.Debit),from,to,symbols.ToArray());
    }
}
