using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;

namespace LifeUp.Infrastructure.Quotes;

public static class FundReportPdf
{
    internal static async Task<FundDisclosure?> ReadAsync(HttpClient client, string id, DateOnly date,
        CancellationToken token)
    {
        var bytes = await client.GetByteArrayAsync($"https://pdf.dfcfw.com/pdf/H2_{id}_1.pdf", token);
        if (!bytes.AsSpan().StartsWith("%PDF-"u8)) return null;
        var info = new ProcessStartInfo("pdftotext")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "-raw", "-enc", "UTF-8", "-", "-" }
        };
        info.Environment.Clear();
        using var process = Process.Start(info);
        if (process == null) return null;
        using var cancel = token.Register(() => { if (!process.HasExited) process.Kill(); });
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEndAsync(token);
        await process.StandardInput.BaseStream.WriteAsync(bytes, token);
        process.StandardInput.Close();
        await process.WaitForExitAsync(token);
        var text = await output;
        return process.ExitCode == 0 ? Parse(text, date, id) : null;
    }

    public static FundDisclosure? Parse(string text, DateOnly date, string id)
    {
        var cover = FundIdentity.Normalize(text[..Math.Min(500, text.Length)]);
        if (!cover.Contains($"{date.Year}年{date.Month}月{date.Day}日")) return null;
        var heading = Regex.Matches(text, @"(?m)^\d+\.\d+ [^\n]{0,80}所有(股票|权益)投资明细\s*$").LastOrDefault();
        if (heading == null) return null;
        var table = text[(heading.Index + heading.Length)..];
        var end = Regex.Match(table, @"(?m)^\d+\.\d+ 报告期内.{0,15}重大变动");
        if (!end.Success) return null;
        table = table[..end.Index];
        var assets = new List<ExposureAsset>();
        if (heading.Groups[1].Value == "股票")
        {
            var lastRank = 0;
            foreach (var line in table.Split('\n').Where(l => Regex.IsMatch(l, @"^\d+\b")))
            {
                var row = Regex.Match(line, @"^(\d+) (\d{5,6}) (.+?) [\d,.]+ [\d,]+\.\d{2} (\d+\.\d{2})$");
                // A and H shares of one issuer can share a rank while both carry distinct weights.
                if (!row.Success || !int.TryParse(row.Groups[1].Value, out var rank) ||
                    rank == 0 || rank < lastRank || rank > lastRank + 1) return null;
                lastRank = rank;
                var ticker = row.Groups[2].Value;
                var market = ticker.Length == 5 ? "116" : ticker.StartsWith('6') ? "1" : "0";
                if (!decimal.TryParse(row.Groups[4].Value, CultureInfo.InvariantCulture, out var weight)) return null;
                assets.Add(new("stock", $"{market}.{ticker}", row.Groups[3].Value, weight));
            }
        }
        else
        {
            // QDII reports often split a 12-character ISIN and company name across several lines.
            var rows = Regex.Split(table, @"(?m)^(\d{1,4})(?:\n| (?=[A-Za-z]))");
            for (var i = 1; i < rows.Length; i += 2)
            {
                if (rows[i] != (assets.Count + 1).ToString(CultureInfo.InvariantCulture)) return null;
                var row = rows[i + 1];
                var isin = Regex.Match(row, @"(?m)^([A-Z]{2}[A-Z0-9]{4})\n?([A-Z0-9]{5}\d)$");
                var weight = Regex.Match(row, @"(?m)[\d,]+\.\d{2} (\d+\.\d{2})$");
                if (!isin.Success || !weight.Success ||
                    !decimal.TryParse(weight.Groups[1].Value, CultureInfo.InvariantCulture, out var pct)) return null;
                var name = string.Concat(row[..isin.Index].Split('\n').SkipWhile(l => !Regex.IsMatch(l, @"[一-龥]")));
                if (name.Length == 0) name = row[..isin.Index].Replace("\n", "").Trim();
                if (name.Length is 0 or > 100) return null;
                assets.Add(new("stock", "ISIN." + isin.Groups[1].Value + isin.Groups[2].Value, name, pct));
            }
        }
        return FullFundReports.Validate(assets, date, id, true);
    }
}
