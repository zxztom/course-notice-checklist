using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class GroupTitles
{
    private readonly Dictionary<string,string> titles = new Dictionary<string,string>(StringComparer.Ordinal);
    private static readonly Regex whitespace = new Regex(@"\s+");
    private static readonly Regex count = new Regex(@"[(（][0-9０-９]{1,5}[)）]$");

    internal GroupTitles(IEnumerable<string> configured)
    {
        foreach (var name in configured) {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 256)
                throw new ArgumentException("群名为空或过长。");
            var canonical = name.Trim();
            var key = Key(canonical);
            if (key.Length == 0) throw new ArgumentException("请使用完整群名。");
            string existing;
            if (titles.TryGetValue(key, out existing) && existing != canonical)
                throw new ArgumentException("群名去除空格或成员数后无法区分。");
            titles[key] = canonical;
        }
        if (titles.Count == 0 || titles.Count > 100) throw new ArgumentException("群名数量无效。");
    }

    private static string Key(string value)
    {
        return count.Replace(whitespace.Replace(value.Normalize(NormalizationForm.FormC), ""), "");
    }

    internal string Match(string title)
    {
        string canonical;
        return !String.IsNullOrWhiteSpace(title) && titles.TryGetValue(Key(title), out canonical) ? canonical : null;
    }
}
