using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CX_RAI.Services
{
    internal static class QuickAskFormats
    {
        internal static string SearchTerm(string query)
        {
            var quote = Regex.Match(query, "[“‘「\"]([^”’」\"]+)[”’」\"]");
            if (quote.Success) return quote.Groups[1].Value.Trim();
            var phrase = Regex.Match(query.Trim(), @"^(?:.*?(?:写过|写到|提到过?|包含|含有|写着|涉及)|(?:which|what)\s+(?:file|document|manual)s?\s+(?:mentions?|contains?|discuss(?:es)?)\s+)(.+?)(?:的(?:文件|说明书|文档|报价)(?:在哪[里儿]?)?|在哪[里儿]?)?[？?。\s]*$", RegexOptions.IgnoreCase);
            return (phrase.Success ? phrase.Groups[1].Value : query).Trim();
        }

        internal static DateTime? CalendarDate(string text, DateTime today)
        {
            text = text ?? "";
            var absolute = Regex.Match(text, @"(?<!\d)(20\d\d)[年/.\-](\d{1,2})[月/.\-](\d{1,2})(?!\d)");
            DateTime date;
            if (absolute.Success)
            {
                if (!DateTime.TryParse(absolute.Groups[1].Value + "-" + absolute.Groups[2].Value + "-" + absolute.Groups[3].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return null;
            }
            else if (text.Contains("明天")) date = today.Date.AddDays(1);
            else if (text.Contains("后天")) date = today.Date.AddDays(2);
            else if (text.Contains("今天")) date = today.Date;
            else
            {
                var weekday = Regex.Match(text, @"下(?:周|星期)([一二三四五六日天])"); if (!weekday.Success) return null;
                int index = "一二三四五六日天".IndexOf(weekday.Groups[1].Value, StringComparison.Ordinal);
                date = today.Date.AddDays(7 - (((int)today.DayOfWeek + 6) % 7) + Math.Min(index, 6));
            }
            var clock = Regex.Match(text, @"(上午|下午|晚上|中午|凌晨)?\s*(\d{1,2}|[一二两三四五六七八九十]{1,3})\s*(?:[:：](\d{2})|[点时](半|\d{1,2}分?)?)");
            if (!clock.Success) return date.Date;
            int hour; string value = clock.Groups[2].Value.Replace('两','二');
            if (!int.TryParse(value, out hour)) hour = value.StartsWith("十") ? 10 + (value.Length == 1 ? 0 : "零一二三四五六七八九".IndexOf(value[1])) : value == "二十" ? 20 : value.Length == 1 ? "零一二三四五六七八九".IndexOf(value[0]) : -1;
            string suffix = clock.Groups[4].Value.TrimEnd('分'); int minute = clock.Groups[3].Success ? int.Parse(clock.Groups[3].Value) : suffix == "半" ? 30 : suffix.Length == 0 ? 0 : int.Parse(suffix);
            if (hour < 0 || hour > 23 || minute > 59) return null;
            string period = clock.Groups[1].Value;
            if (period.Length > 0 && hour > 12) return null;
            if ((period == "下午" || period == "晚上" || period == "中午" && hour < 6) && hour < 12) hour += 12;
            if ((period == "凌晨" || period == "上午") && hour == 12) hour = 0;
            return date.Date.AddHours(hour).AddMinutes(minute);
        }

        internal static string[] Receipt(string text)
        {
            var amount = Regex.Match(text, @"(?:价税合计|实付|合计|\btotal)\s*[:：]?\s*([¥￥$€]|CNY|USD|EUR)?\s*(\d{1,12}(?:\.\d{1,2})?)(?![\d.,])", RegexOptions.IgnoreCase);
            var merchant = Regex.Match(text, @"(?:商户|商家|销售方名称|merchant)\s*[:：]\s*([^\r\n\t]+)", RegexOptions.IgnoreCase);
            string currency = amount.Groups[1].Value.ToUpperInvariant();
            return new[] { Regex.Match(text, @"20\d{2}[-年/.]\d{1,2}[-月/.]\d{1,2}").Value, merchant.Groups[1].Value.Trim(), currency == "￥" ? "CNY" : currency == "€" ? "EUR" : currency, amount.Groups[2].Value };
        }

        internal static string Expenses(string text)
        {
            var totals = new Dictionary<string, decimal>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var csv = new StringBuilder("日期,商户,币种,金额,核对\r\n");
            foreach (string line in text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var cells = line.TrimEnd('\r').Split('\t').Select(cell => cell.Trim()).ToArray(); if (cells.Length != 4) throw new InvalidDataException("每行需要 4 列。");
                string currency = cells[2].ToUpperInvariant(); decimal amount;
                string note = "日期、商户、币种或金额待核对，未计入";
                if (cells[0].Length > 0 && cells[1].Length > 0 && Regex.IsMatch(currency, "^[A-Z]{3}$") && Regex.IsMatch(cells[3], @"^\d{1,12}(?:\.\d{1,2})?$") && decimal.TryParse(cells[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
                {
                    string key = string.Join("\t", cells[0], cells[1], currency, amount.ToString("F2", CultureInfo.InvariantCulture));
                    note = seen.Add(key) ? "" : "疑似重复，未计入";
                    if (note.Length == 0) { totals.TryGetValue(currency, out var total); totals[currency] = total + amount; }
                }
                csv.AppendLine(string.Join(",", cells.Concat(new[] { note }).Select(cell => "\"" + (Regex.IsMatch(cell, @"^[=+@\-]") ? "'" : "") + cell.Replace("\"", "\"\"") + "\"")));
            }
            foreach (var total in totals) csv.AppendLine(",合计," + total.Key + "," + total.Value.ToString("F2", CultureInfo.InvariantCulture) + ","); return csv.ToString();
        }
    }
}
