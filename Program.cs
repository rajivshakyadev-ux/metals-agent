using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
var token = Environment.GetEnvironmentVariable("TELEGRAM_TOKEN");
var chatId = Environment.GetEnvironmentVariable("TELEGRAM_CHAT_ID");

// Symbol and EPS. Replace null with a value, e.g. 12.50m
var stocks = new (string Symbol, decimal? Eps)[]
{
    ("HDL", 23.32m), ("GHL", 0.07m), ("NABIL", 33.89m),
    ("NRIC", null), ("AKJCL", null), ("AKPL", null), ("BFC", null),
    ("CGH", null), ("CIT", null), ("GBIME", null), ("HIDCL", null),
    ("HLI", null), ("HRL", null), ("JBBL", null), ("JBLB", null),
    ("JOSHI", null), ("KSBBL", null), ("MBJC", null), ("NHPC", null),
    ("NTC", null), ("RADHI", null), ("SAGAR", null), ("SHL", null),
    ("SPC", null), ("UPCL", null)
};

async Task Send(string message)
{
    var res = await http.PostAsJsonAsync(
        $"https://api.telegram.org/bot{token}/sendMessage",
        new { chat_id = chatId, text = message });

    if (res.IsSuccessStatusCode)
    {
        Console.WriteLine("Sent");
        return;
    }

    Console.WriteLine($"Failed: {res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    Environment.ExitCode = 1; // marks the run red, other messages still send
}

// News
async Task SendNews(string title, string url)
{
    try
    {
        var xml = await http.GetStringAsync(url);
        var items = XDocument.Parse(xml.Trim())
            .Descendants("item")
            .Take(5)
            .Select((x, i) =>
                $"{i + 1}. {((string?)x.Element("title"))?.Trim()}\n" +
                $"{((string?)x.Element("link"))?.Trim()}")
            .ToList();

        if (items.Count == 0) throw new Exception("no news found");

        await Send($"{title}\n\n{string.Join("\n\n", items)}");
    }
    catch (Exception ex)
    {
        await Send($"{title} not available: {ex.Message}");
    }
}

Console.WriteLine("NEWS VERSION");
await SendNews("Top 5 World News", "https://feeds.bbci.co.uk/news/world/rss.xml");
await SendNews("Top 5 Nepal News", "https://english.onlinekhabar.com/feed");


// Gold and silver
try
{
    var today = DateTime.UtcNow;
    var fx = await http.GetFromJsonAsync<JsonElement>(
        "https://www.nrb.org.np/api/forex/v1/rates?page=1&per_page=10" +
        $"&from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}");

    var usd = decimal.Parse(
        fx.GetProperty("data").GetProperty("payload").EnumerateArray()
          .OrderByDescending(d => d.GetProperty("date").GetString()).First()
          .GetProperty("rates").EnumerateArray()
          .First(r => r.GetProperty("currency").GetProperty("iso3").GetString() == "USD")
          .GetProperty("sell").GetString()!,
        CultureInfo.InvariantCulture);

    async Task<decimal> Price(string s) =>
        (await http.GetFromJsonAsync<JsonElement>($"https://api.gold-api.com/price/{s}"))
        .GetProperty("price").GetDecimal();

    var gold = await Price("XAU");
    var silver = await Price("XAG");
    const decimal tola = 11.6638m / 31.1035m;

    await Send($"Gold and silver, {DateTime.Now:dd MMM yyyy}\n" +
               $"Gold: about Rs {gold * tola * usd:N0}/tola\n" +
               $"Silver: about Rs {silver * tola * usd:N0}/tola\n" +
               "International estimate, not the FENEGOSIDA rate.");
}
catch (Exception ex)
{
    await Send($"Gold and silver not available: {ex.Message}");
}

// NEPSE
var report = "NEPSE watchlist (52-week High / All-time Low)";
var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

async Task<string> AllTimeLow(string symbol)
{
    var data = await http.GetFromJsonAsync<JsonElement>(
        "https://merolagani.com/handlers/TechnicalChartHandler.ashx" +
        $"?type=get_advanced_chart&symbol={symbol}&resolution=1D" +
        $"&rangeStartDate=946684800&rangeEndDate={now}" + // from year 2000
        "&from=&isAdjust=1&currencyCode=NPR");

    var times = data.GetProperty("t").EnumerateArray().Select(x => x.GetInt64()).ToArray();
    var lows = data.GetProperty("l").EnumerateArray().Select(x => x.GetDecimal()).ToArray();

    var min = lows.Select((price, i) => (price, i))
                  .Where(x => x.price > 0)
                  .MinBy(x => x.price);

    DateTime Date(long t) => DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime;

    return $"{min.price:0.##} on {Date(times[min.i]):dd MMM yyyy} (data since {Date(times[0]):yyyy})";
}

foreach (var (symbol, eps) in stocks)
{
    report += $"\n\n{symbol}: ";

    try
    {
        var html = await http.GetStringAsync(
            $"https://www.sharesansar.com/company/{symbol.ToLower()}");
        var page = Regex.Replace(WebUtility.HtmlDecode(
            Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ");

        var ltp = Regex.Match(page, @"Ltp:\s*([\d,.]+)", RegexOptions.IgnoreCase);
        var range = Regex.Match(page,
            @"52 Week High-Low\s*:\s*([\d,.]+)\s*-\s*([\d,.]+)", RegexOptions.IgnoreCase);
        if (!ltp.Success || !range.Success) throw new Exception("data not found");

        report += $"Rs {ltp.Groups[1].Value} | EPS {eps?.ToString() ?? "n/a"}" +
                  $"\n52w H {range.Groups[1].Value}";
    }
    catch (Exception ex)
    {
        report += $"price not available ({ex.Message})";
    }

    try
    {
        report += $"\nAll-time L {await AllTimeLow(symbol)}";
    }
    catch (Exception ex)
    {
        report += $"\nAll-time L not available ({ex.Message})";
    }

    await Task.Delay(1000); // be gentle with the websites
}

await Send(report);
