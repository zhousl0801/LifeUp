using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LifeUp.Application.Funds;

namespace LifeUp.Infrastructure.Quotes;

public static class FundReportPdf
{
    private const string MarketCn = "cn";
    private const string MarketHk = "hk";
    private const string MarketUs = "us";
    private const string MarketOverseas = "overseas";

    private const string BloombergExchangePattern =
        "US|HK|CH|CN|JP|KS|KQ|TT|TW|KR|LN|GY|GR|FP|SW|SS|SZ|SP|AU|IN|TO|NA|BB|IM|SM|DC|NO|FH|AV|ID|MK|TB|PM|VN|SR|BZ|MM";

    // 第一层：完整交易所关键词，避免「香港联合交易所 美国」等复合文本被第二层国家/地区词抢判。
    private static readonly string[] s_usExchangeKeywords =
        ["纳斯达克", "纽约证券交易所", "纽约交易所", "纽交所", "美交所", "美国证券交易所"];

    private static readonly string[] s_hkExchangeKeywords =
        ["香港联合交易所", "香港联交所", "香港交易所", "港交所"];

    private static readonly string[] s_overseasExchangeKeywords =
        [
            "韩国证券交易所", "韩国交易所", "台湾证券交易所", "台湾交易所", "台湾柜买中心",
            "东京证券交易所", "大阪证券交易所", "伦敦证券交易所", "法兰克福证券交易所",
            "德意志交易所", "泛欧证券交易所", "巴黎证券交易所", "瑞士证券交易所",
            "新加坡交易所", "澳大利亚证券交易所", "印度国家证券交易所", "孟买证券交易所",
            "多伦多证券交易所", "泛欧"
        ];

    private static readonly string[] s_cnExchangeKeywords =
        ["上海证券交易所", "深圳证券交易所", "北京证券交易所", "上交所", "深交所", "北交所"];

    // ASCII 交易所缩写在保留空白的大写原文上按词边界匹配，防止 ASSET/SENSETIME/SERVICES 等英文词被裸子串误伤。
    private static readonly Regex s_usExchangeAsciiRegex = new(
        @"(?<![A-Z0-9])(?:NASDAQ|NYSE|AMEX|OTC)(?![A-Z0-9])",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_hkExchangeAsciiRegex = new(
        @"(?<![A-Z0-9])(?:HKEX|SEHK)(?![A-Z0-9])",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_overseasExchangeAsciiRegex = new(
        @"(?<![A-Z0-9])(?:KRX|TWSE|TPEX|TSE|LSE|XETRA|EURONEXT|SGX|ASX|NSE|TSX)(?![A-Z0-9])",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_cnExchangeAsciiRegex = new(
        @"(?<![A-Z0-9])(?:SSE|SZSE)(?![A-Z0-9])",
        RegexOptions.CultureInvariant);

    // 第二层：国家/地区词；移除单字“沪”“深”，避免误伤“沪电股份”“深南电路”等公司名。
    private static readonly string[] s_usRegionKeywords =
        ["美国", "纽约"];

    private static readonly string[] s_hkRegionKeywords =
        ["香港"];

    private static readonly string[] s_overseasRegionKeywords =
        [
            "韩国", "台湾", "东京", "大阪", "日本", "伦敦", "英国", "法兰克福", "德国",
            "巴黎", "法国", "瑞士", "新加坡", "澳大利亚", "印度", "孟买", "多伦多",
            "加拿大", "荷兰", "瑞典", "意大利", "西班牙", "沙特", "巴西", "越南", "马来西亚",
            "泰国", "印尼", "菲律宾", "欧洲", "亚太"
        ];

    private static readonly string[] s_cnRegionKeywords =
        ["中国A股", "上海", "深圳", "北京"];

    private static readonly Regex s_headingRegex = new(
        @"(?m)^\d+\.\d+ [^\n]{0,80}所有(股票|权益)投资明细\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_endRegex = new(
        @"(?m)^\d+\.\d+ 报告期内.{0,15}重大变动",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_totalRowRegex = new(
        @"(?m)^[ \t]*合[ \t]*计(?=\s|$|[\d,])",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_domesticRowRegex = new(
        @"^(\d+) (\d{5,6}) (.+?) [\d,.]+ [\d,]+\.\d{2} (\d+\.\d{2})\r?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_rankCandidateRegex = new(
        @"^(\d{1,4})(?:$|[ \t]+(.+))$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_yearPrefixRegex = new(
        @"^\d{4}\s*年",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_pagePrefixRegex = new(
        @"^\d+\s*页",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_pageFooterRegex = new(
        @"^(?:第\s*\d+\s*页(?:\s*/?\s*共?\s*\d+\s*页)?|\d+\s*页(?:\s*/\s*\d+\s*页)?|共\s*\d+\s*页)$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_reportHeaderRegex = new(
        @"^.*20\d{2}\s*年\s*(?:第[一二三四]季度|中期|半年度|年度)报告(?:\s*第\s*\d+\s*页.*)?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_unitLineRegex = new(
        @"^(?:金额)?单位\s*[:：]\s*(?:人民币)?元$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_continuedHeaderRegex = new(
        @"^[（(]?续表?[）)]?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_tableHeaderStartRegex = new(
        @"^序号(?=$|\s|公司|证券|股票)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_exchangeOnlyRegex = new(
        $@"^(?:{BloombergExchangePattern})$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_tickerWithExchangePrefixRegex = new(
        $@"^\d{{1,4}}[ \t]+(?:{BloombergExchangePattern})(?=\s|[\u4e00-\u9fa5]|$)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_valueAndWeightOnlyRegex = new(
        @"^[\d,]+\.\d{2}[ \t]+\d+\.\d{2}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_weightRegex = new(
        @"(?m)[\d,]+\.\d{2}[ \t]+(\d+\.\d{2})\r?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_trailingSharesRegex = new(
        @"[\d,]+(?:\.\d+)?\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_isinRegex = new(
        @"(?m)(?<![A-Za-z0-9])([A-Z]{2}[A-Z0-9]{4})\r?\n?([A-Z0-9]{5}\d)(?=\s|[\u4e00-\u9fa5]|$)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_bloombergWithSpaceRegex = new(
        $@"(?m)(?<![A-Za-z0-9./-])([A-Z0-9]{{1,8}}(?:[./-][A-Z0-9]{{1,3}})?)[ \t\r\n]+({BloombergExchangePattern})(?=\s|[\u4e00-\u9fa5]|$)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_bloombergCompactRegex = new(
        $@"(?m)(?<![A-Za-z0-9./-])([A-Z0-9]{{1,8}}(?:[./-][A-Z0-9]{{1,3}})?)({BloombergExchangePattern})(?=\s|[\u4e00-\u9fa5]|$)",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_digitRegex = new(
        @"\d",
        RegexOptions.CultureInvariant);

    private static readonly Regex s_cjkRegex = new(
        @"[\u4e00-\u9fa5]",
        RegexOptions.CultureInvariant);

    internal static async Task<FundDisclosure?> ReadAsync(
        HttpClient client,
        string id,
        DateOnly date,
        CancellationToken token)
    {
        var bytes = await client.GetByteArrayAsync($"https://pdf.dfcfw.com/pdf/H2_{id}_1.pdf", token);

        if (!bytes.AsSpan().StartsWith("%PDF-"u8))
        {
            return null;
        }

        var info = new ProcessStartInfo("pdftotext")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "-raw", "-enc", "UTF-8", "-", "-" }
        };
        info.Environment.Clear();

        using var process = Process.Start(info);

        if (process is null)
        {
            return null;
        }

        using var cancel = token.Register(() =>
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        });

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

        if (!cover.Contains($"{date.Year}年{date.Month}月{date.Day}日", StringComparison.Ordinal))
        {
            return null;
        }

        var heading = s_headingRegex.Matches(text).LastOrDefault();

        if (heading is null)
        {
            return null;
        }

        var table = text[(heading.Index + heading.Length)..];
        var end = s_endRegex.Match(table);

        if (!end.Success)
        {
            return null;
        }

        table = table[..end.Index];
        var assets = heading.Groups[1].Value == "股票"
            ? ParseDomesticStocks(table)
            : ParseOverseasEquities(table);

        if (assets is null)
        {
            return null;
        }

        var result = FullFundReports.Validate(assets, date, id, true);

        if (result is null)
        {
            return null;
        }

        return result with { MarketChecked = true };
    }

    internal static string? MapReportMarket(string? marketText)
    {
        if (string.IsNullOrWhiteSpace(marketText))
        {
            return null;
        }

        var upperText = marketText.ToUpperInvariant();
        var normalized = string.Concat(upperText.Where(character => !char.IsWhiteSpace(character)));
        var exchangeMarket = MapExchangeMarket(upperText, normalized);

        if (exchangeMarket is not null)
        {
            return exchangeMarket;
        }

        return MapByKeywords(
            normalized,
            s_usRegionKeywords,
            s_hkRegionKeywords,
            s_overseasRegionKeywords,
            s_cnRegionKeywords);
    }

    private static string? MapExchangeMarket(string upperText, string normalized)
    {
        if (ContainsAny(normalized, s_usExchangeKeywords) || s_usExchangeAsciiRegex.IsMatch(upperText))
        {
            return MarketUs;
        }

        // 先判香港与台湾等海外地区，避免“中国香港”“中国台湾”误落入中国 A 股。
        if (ContainsAny(normalized, s_hkExchangeKeywords) || s_hkExchangeAsciiRegex.IsMatch(upperText))
        {
            return MarketHk;
        }

        if (ContainsAny(normalized, s_overseasExchangeKeywords) || s_overseasExchangeAsciiRegex.IsMatch(upperText))
        {
            return MarketOverseas;
        }

        if (ContainsAny(normalized, s_cnExchangeKeywords) || s_cnExchangeAsciiRegex.IsMatch(upperText))
        {
            return MarketCn;
        }

        return null;
    }

    private static string? MapByKeywords(
        string normalized,
        string[] usKeywords,
        string[] hkKeywords,
        string[] overseasKeywords,
        string[] cnKeywords)
    {
        if (ContainsAny(normalized, usKeywords))
        {
            return MarketUs;
        }

        // 先判香港与台湾等海外地区，避免“中国香港”“中国台湾”误落入中国 A 股。
        if (ContainsAny(normalized, hkKeywords))
        {
            return MarketHk;
        }

        if (ContainsAny(normalized, overseasKeywords))
        {
            return MarketOverseas;
        }

        if (ContainsAny(normalized, cnKeywords))
        {
            return MarketCn;
        }

        return null;
    }

    private static bool IsExchangeMarket(string? marketText)
    {
        if (string.IsNullOrWhiteSpace(marketText))
        {
            return false;
        }

        var upperText = marketText.ToUpperInvariant();
        var normalized = string.Concat(upperText.Where(character => !char.IsWhiteSpace(character)));
        return MapExchangeMarket(upperText, normalized) is not null;
    }

    private static List<ExposureAsset>? ParseDomesticStocks(string table)
    {
        var assets = new List<ExposureAsset>();
        var lastRank = 0;

        foreach (var line in table.Split('\n').Where(line => Regex.IsMatch(line, @"^\d+\b")))
        {
            var row = s_domesticRowRegex.Match(line);

            // A and H shares of one issuer can share a rank while both carry distinct weights.
            if (!row.Success
                || !int.TryParse(row.Groups[1].Value, out var rank)
                || rank == 0
                || rank < lastRank
                || rank > lastRank + 1)
            {
                return null;
            }

            lastRank = rank;
            var ticker = row.Groups[2].Value;
            var prefix = ticker.Length == 5
                ? "116"
                : ticker.StartsWith('6') ? "1" : "0";
            var market = ticker.Length == 5 ? MarketHk : MarketCn;

            if (!decimal.TryParse(row.Groups[4].Value, CultureInfo.InvariantCulture, out var weight))
            {
                return null;
            }

            assets.Add(new ExposureAsset("stock", $"{prefix}.{ticker}", row.Groups[3].Value, weight, market));
        }

        return assets;
    }

    private static List<ExposureAsset>? ParseOverseasEquities(string table)
    {
        var normalizedTable = table
            .Replace('\f', '\n')
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var totalRow = s_totalRowRegex.Match(normalizedTable);

        if (totalRow.Success)
        {
            normalizedTable = normalizedTable[..totalRow.Index];
        }

        var lines = CleanOverseasTableLines(normalizedTable);
        var blocks = SplitOverseasRankBlocks(lines);
        var assets = new List<ExposureAsset>();
        var lastBlockRank = 0;
        string? lastBlockName = null;

        foreach (var block in blocks)
        {
            var inheritedName = block.Rank == lastBlockRank ? lastBlockName : null;

            if (!ParseOverseasRankBlock(block.Content, inheritedName, out var blockLastName, assets))
            {
                return null;
            }

            lastBlockRank = block.Rank;
            lastBlockName = blockLastName;
        }

        return assets;
    }

    private static List<string> CleanOverseasTableLines(string table)
    {
        var rawLines = table.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        var cleaned = new List<string>(rawLines.Count);

        for (var i = 0; i < rawLines.Count; i++)
        {
            var line = rawLines[i];

            if (IsPageNoiseLine(line))
            {
                continue;
            }

            if (s_tableHeaderStartRegex.IsMatch(line) && TryFindRepeatedHeaderEnd(rawLines, i, out var headerEnd))
            {
                i = headerEnd;
                continue;
            }

            cleaned.Add(line);
        }

        return cleaned;
    }

    private static bool IsPageNoiseLine(string line)
    {
        if (s_pageFooterRegex.IsMatch(line)
            || s_unitLineRegex.IsMatch(line)
            || s_continuedHeaderRegex.IsMatch(line))
        {
            return true;
        }

        return line.Length < 100 && s_reportHeaderRegex.IsMatch(line);
    }

    private static bool TryFindRepeatedHeaderEnd(List<string> lines, int startIndex, out int endIndex)
    {
        var builder = new StringBuilder();
        var limit = Math.Min(lines.Count, startIndex + 20);

        for (var i = startIndex; i < limit; i++)
        {
            builder.Append(string.Concat(lines[i].Where(character => !char.IsWhiteSpace(character))));
            var combined = builder.ToString();

            if (combined.Contains("净值比例", StringComparison.Ordinal))
            {
                endIndex = i;

                if (!lines[i].Contains('%', StringComparison.Ordinal)
                    && !lines[i].Contains('％', StringComparison.Ordinal)
                    && i + 1 < lines.Count
                    && Regex.IsMatch(lines[i + 1], @"^[（(][%％][）)]$"))
                {
                    endIndex = i + 1;
                }

                return true;
            }
        }

        endIndex = startIndex;
        return false;
    }

    private static List<RankBlock> SplitOverseasRankBlocks(List<string> lines)
    {
        var blocks = new List<RankBlock>();
        var currentLines = new List<string>();
        var currentRank = 0;
        var lastRank = 0;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var nextLine = i + 1 < lines.Count ? lines[i + 1] : null;

            if (TryMatchOverseasRankStart(line, nextLine, lastRank, out var rank, out var remainder))
            {
                if (currentLines.Count > 0)
                {
                    blocks.Add(new RankBlock(currentRank, string.Join('\n', currentLines)));
                    currentLines.Clear();
                }

                currentRank = rank;
                lastRank = rank;

                if (remainder.Length > 0)
                {
                    currentLines.Add(remainder);
                }

                continue;
            }

            if (lastRank == 0)
            {
                continue;
            }

            currentLines.Add(line);
        }

        if (currentLines.Count > 0)
        {
            blocks.Add(new RankBlock(currentRank, string.Join('\n', currentLines)));
        }

        return blocks;
    }

    private static bool TryMatchOverseasRankStart(
        string line,
        string? nextLine,
        int lastRank,
        out int rank,
        out string remainder)
    {
        rank = 0;
        remainder = string.Empty;

        if (s_yearPrefixRegex.IsMatch(line)
            || s_pagePrefixRegex.IsMatch(line)
            || s_tickerWithExchangePrefixRegex.IsMatch(line))
        {
            return false;
        }

        var match = s_rankCandidateRegex.Match(line);

        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRank)
            || parsedRank <= 0)
        {
            return false;
        }

        var isExpectedNext = parsedRank == lastRank + 1;
        var isSameRank = lastRank > 0 && parsedRank == lastRank;

        if (!isExpectedNext && !isSameRank)
        {
            return false;
        }

        var candidateRemainder = match.Groups[2].Success ? match.Groups[2].Value.Trim() : string.Empty;

        if (candidateRemainder.Length == 0)
        {
            if (nextLine is not null && s_exchangeOnlyRegex.IsMatch(nextLine))
            {
                return false;
            }

            if (nextLine is not null && s_valueAndWeightOnlyRegex.IsMatch(nextLine))
            {
                return false;
            }
        }
        else if (s_valueAndWeightOnlyRegex.IsMatch(candidateRemainder))
        {
            return false;
        }

        rank = parsedRank;
        remainder = candidateRemainder;
        return true;
    }

    private static bool ParseOverseasRankBlock(
        string block,
        string? inheritedName,
        out string? lastName,
        List<ExposureAsset> assets)
    {
        lastName = inheritedName;
        var weightMatches = s_weightRegex.Matches(block);

        if (weightMatches.Count == 0)
        {
            return false;
        }

        var segmentStart = 0;

        foreach (Match weightMatch in weightMatches)
        {
            if (!decimal.TryParse(weightMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var pct))
            {
                return false;
            }

            var beforeWeight = block[segmentStart..weightMatch.Index];
            segmentStart = weightMatch.Index + weightMatch.Length;
            var sharesMatch = s_trailingSharesRegex.Match(beforeWeight);
            var beforeShares = sharesMatch.Success
                ? beforeWeight[..sharesMatch.Index]
                : beforeWeight;
            var security = TryParseSecurityCode(beforeShares, lastName);

            if (security is null)
            {
                return false;
            }

            var extracted = ExtractNameAndMarket(beforeShares, security, lastName);

            if (extracted is null || extracted.Name.Length is 0 or > 100)
            {
                return false;
            }

            lastName = extracted.Name;
            assets.Add(new ExposureAsset("stock", security.Key, extracted.Name, pct, extracted.Market));
        }

        return true;
    }

    private static ExtractedAsset? ExtractNameAndMarket(
        string beforeShares,
        ParsedSecurity security,
        string? lastName)
    {
        var nameRegion = beforeShares[..security.CodeStart];
        var name = SelectPreferredName(nameRegion.Split('\n'));

        if (name.Length > 0)
        {
            return new ExtractedAsset(name, security.Market);
        }

        var afterLines = beforeShares[security.CodeEnd..]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        if (afterLines.Length == 0)
        {
            return lastName is null ? null : new ExtractedAsset(lastName, security.Market);
        }

        var isSeparateExchangeNamedIssuer = afterLines.Length >= 2
            && IsExchangeMarket(afterLines[0])
            && IsExchangeMarket(afterLines[1]);

        if (lastName is not null
            && !isSeparateExchangeNamedIssuer
            && afterLines.All(line => MapReportMarket(line) is not null))
        {
            var continuationMarket = MapReportMarket(string.Join('\n', afterLines)) ?? security.Market;
            return new ExtractedAsset(lastName, continuationMarket);
        }

        if (afterLines.Length == 1)
        {
            var split = TrySplitSingleLineNameAndMarket(afterLines[0]);

            if (split is not null)
            {
                return split;
            }

            if (lastName is null && MapReportMarket(afterLines[0]) is not null)
            {
                return null;
            }

            return new ExtractedAsset(afterLines[0], security.Market);
        }

        // 代码在前列顺序下始终保留首行作为公司名称，避免“香港交易所”“北京控股”等名称被市场关键词吞空。
        var nameLines = new List<string> { afterLines[0] };

        for (var i = 1; i < afterLines.Length; i++)
        {
            if (MapReportMarket(afterLines[i]) is not null)
            {
                break;
            }

            nameLines.Add(afterLines[i]);
        }

        var resolvedName = SelectPreferredName(nameLines);
        var resolvedMarket = MapReportMarket(string.Join('\n', afterLines.Skip(nameLines.Count)))
            ?? security.Market;
        return new ExtractedAsset(resolvedName, resolvedMarket);
    }

    private static ExtractedAsset? TrySplitSingleLineNameAndMarket(string line)
    {
        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Length < 2)
        {
            return null;
        }

        var marketStart = -1;
        string? market = null;

        for (var i = tokens.Length - 1; i >= 1; i--)
        {
            var suffix = string.Join(' ', tokens[i..]);
            var candidate = MapReportMarket(suffix);

            if (candidate is not null)
            {
                marketStart = i;
                market = candidate;
                break;
            }
        }

        if (marketStart < 1 || market is null)
        {
            return null;
        }

        while (marketStart > 1 && IsExchangeMarket(tokens[marketStart - 1]))
        {
            marketStart--;
            market = MapReportMarket(string.Join(' ', tokens[marketStart..])) ?? market;
        }

        var prefix = string.Join(' ', tokens[..marketStart]).Trim();
        return prefix.Length > 0 ? new ExtractedAsset(prefix, market) : null;
    }

    private static string SelectPreferredName(IEnumerable<string> lines)
    {
        var trimmed = lines
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var cjkLines = trimmed.SkipWhile(line => !s_cjkRegex.IsMatch(line)).ToArray();
        return cjkLines.Length > 0 ? string.Concat(cjkLines).Trim() : string.Join(' ', trimmed);
    }

    private static ParsedSecurity? TryParseSecurityCode(string beforeShares, string? lastName)
    {
        var isinMatch = s_isinRegex.Match(beforeShares);

        if (isinMatch.Success)
        {
            var codeEnd = isinMatch.Index + isinMatch.Length;
            var market = MapReportMarket(beforeShares[codeEnd..]);
            var key = "ISIN." + isinMatch.Groups[1].Value + isinMatch.Groups[2].Value;
            return new ParsedSecurity(key, isinMatch.Index, codeEnd, market);
        }

        var spacedMatches = s_bloombergWithSpaceRegex.Matches(beforeShares);

        // 1. 优先命中紧跟市场列的带空格代码（排除无意义跨行拼接，避免误吞英文名 + IN）。
        for (var i = spacedMatches.Count - 1; i >= 0; i--)
        {
            var match = spacedMatches[i];
            var separator = GetMatchSeparator(match);

            if (separator.Contains('\n') && !IsStandaloneWrappedCode(beforeShares, match))
            {
                continue;
            }

            var codeEnd = match.Index + match.Length;
            var immediateMarket = MapReportMarket(GetImmediateMarketText(beforeShares, codeEnd));

            if (immediateMarket is not null)
            {
                var key = $"BBG.{match.Groups[1].Value}.{match.Groups[2].Value}";
                return new ParsedSecurity(key, match.Index, codeEnd, immediateMarket);
            }
        }

        // 2. 独立带空格代码（含纯字母代码如 MU US / LRCX US，含数字者优先）置于紧缩代码之前，避免被英文公司名劫持。
        var standaloneSpaced = FindPreferredSpacedFallback(beforeShares, spacedMatches, requireStandalone: true);

        if (standaloneSpaced is not null)
        {
            return standaloneSpaced;
        }

        // 3. 紧缩代码必须紧邻市场列、独立成行（或前侧非 ASCII 字母词），且含数字或为短纯字母代码并存在有效公司名。
        var compactMatches = s_bloombergCompactRegex.Matches(beforeShares);

        for (var i = compactMatches.Count - 1; i >= 0; i--)
        {
            var match = compactMatches[i];

            if (!IsValidCompactCandidate(beforeShares, match, lastName))
            {
                continue;
            }

            var codeEnd = match.Index + match.Length;
            var immediateMarket = MapReportMarket(GetImmediateMarketText(beforeShares, codeEnd));

            if (immediateMarket is not null)
            {
                var key = $"BBG.{match.Groups[1].Value}.{match.Groups[2].Value}";
                return new ParsedSecurity(key, match.Index, codeEnd, immediateMarket);
            }
        }

        // 4. 其余非独立单行带空格代码回退。
        var spacedFallback = FindPreferredSpacedFallback(beforeShares, spacedMatches, requireStandalone: false);

        if (spacedFallback is not null)
        {
            return spacedFallback;
        }

        // 5. 兜底仅接受整行独立且含数字的紧缩代码（如 285AJP、2513HK）。
        for (var i = compactMatches.Count - 1; i >= 0; i--)
        {
            var match = compactMatches[i];

            if (!s_digitRegex.IsMatch(match.Groups[1].Value) || !IsStandaloneOnLine(beforeShares, match))
            {
                continue;
            }

            var codeEnd = match.Index + match.Length;
            var market = MapReportMarket(beforeShares[codeEnd..]);
            var key = $"BBG.{match.Groups[1].Value}.{match.Groups[2].Value}";
            return new ParsedSecurity(key, match.Index, codeEnd, market);
        }

        return null;
    }

    private static bool IsValidCompactCandidate(string beforeShares, Match match, string? lastName)
    {
        if (!IsStandaloneOnLine(beforeShares, match) && IsPrecededByAsciiWordOnLine(beforeShares, match.Index))
        {
            return false;
        }

        var symbol = match.Groups[1].Value;

        if (s_digitRegex.IsMatch(symbol))
        {
            return true;
        }

        if (symbol.Length > 5)
        {
            return false;
        }

        var hasNameBefore = !string.IsNullOrWhiteSpace(beforeShares[..match.Index]);
        return hasNameBefore || !string.IsNullOrWhiteSpace(lastName);
    }

    private static bool IsPrecededByAsciiWordOnLine(string text, int index)
    {
        var cursor = index - 1;

        while (cursor >= 0 && text[cursor] is ' ' or '\t' or '\r')
        {
            cursor--;
        }

        while (cursor >= 0 && text[cursor] is not ('\n' or ' ' or '\t' or '\r'))
        {
            if (char.IsAsciiLetter(text[cursor]))
            {
                return true;
            }

            cursor--;
        }

        return false;
    }

    private static ParsedSecurity? FindPreferredSpacedFallback(
        string beforeShares,
        MatchCollection spacedMatches,
        bool requireStandalone)
    {
        ParsedSecurity? standaloneMatch = null;
        ParsedSecurity? singleLineMatch = null;

        for (var i = spacedMatches.Count - 1; i >= 0; i--)
        {
            var match = spacedMatches[i];
            var separator = GetMatchSeparator(match);
            var isWrappedStandalone = separator.Contains('\n') && IsStandaloneWrappedCode(beforeShares, match);

            if (separator.Contains('\n') && !isWrappedStandalone)
            {
                continue;
            }

            var isStandalone = isWrappedStandalone || IsStandaloneOnLine(beforeShares, match);
            var hasDigit = s_digitRegex.IsMatch(match.Groups[1].Value);

            if (requireStandalone && !isStandalone)
            {
                continue;
            }

            var codeEnd = match.Index + match.Length;
            var market = MapReportMarket(beforeShares[codeEnd..]);
            var key = $"BBG.{match.Groups[1].Value}.{match.Groups[2].Value}";
            var candidate = new ParsedSecurity(key, match.Index, codeEnd, market);

            if (isStandalone && hasDigit)
            {
                return candidate;
            }

            if (isStandalone && standaloneMatch is null)
            {
                standaloneMatch = candidate;
            }

            if (!separator.Contains('\n') && singleLineMatch is null)
            {
                singleLineMatch = candidate;
            }
        }

        return standaloneMatch ?? singleLineMatch;
    }

    private static string? GetImmediateMarketText(string beforeShares, int codeEnd)
    {
        var after = beforeShares[codeEnd..];
        var newlineIndex = after.IndexOf('\n');

        if (newlineIndex >= 0)
        {
            var sameLine = after[..newlineIndex].Trim();

            if (sameLine.Length > 0)
            {
                return sameLine;
            }

            foreach (var line in after[(newlineIndex + 1)..].Split('\n'))
            {
                var trimmed = line.Trim();

                if (trimmed.Length > 0)
                {
                    return trimmed;
                }
            }

            return null;
        }

        var trimmedRest = after.Trim();
        return trimmedRest.Length > 0 ? trimmedRest : null;
    }

    private static ReadOnlySpan<char> GetMatchSeparator(Match match)
    {
        return match.Value.AsSpan(
            match.Groups[1].Length,
            match.Groups[2].Index - (match.Index + match.Groups[1].Length));
    }

    private static bool IsStandaloneOnLine(string text, Match match)
    {
        return IsLineStartBoundary(text, match.Index)
            && IsLineEndBoundary(text, match.Index + match.Length);
    }

    private static bool IsStandaloneWrappedCode(string text, Match match)
    {
        return IsLineStartBoundary(text, match.Index)
            && IsLineEndBoundary(text, match.Index + match.Length)
            && IsLineEndBoundary(text, match.Groups[1].Index + match.Groups[1].Length)
            && IsLineStartBoundary(text, match.Groups[2].Index);
    }

    private static bool IsLineStartBoundary(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            if (text[i] == '\n')
            {
                return true;
            }

            if (text[i] is not (' ' or '\t' or '\r'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLineEndBoundary(string text, int index)
    {
        for (var i = index; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                return true;
            }

            if (text[i] is not (' ' or '\t' or '\r'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record RankBlock(int Rank, string Content);

    private sealed record ExtractedAsset(string Name, string? Market);

    private sealed record ParsedSecurity(string Key, int CodeStart, int CodeEnd, string? Market);
}
