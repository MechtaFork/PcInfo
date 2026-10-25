using System.Text;
using System.Text.RegularExpressions;
using PcInfo.Core.Hardware;

namespace PcInfo.Core.Report;

/// <summary>
/// Что не должно попасть в отчёт «мой ПК» ни при каких данных: MAC, UUID/GUID, ключи
/// продукта, слова «serial»/«серийный», имя ПК и пользователя. Сборщик эти поля и так
/// не собирает; эта проверка - последняя граница перед сохранением (закон ReportPrivacyLaws).
/// </summary>
public static class Privacy
{
    public static readonly (string Name, Regex Pattern)[] Forbidden =
    {
        ("MAC", new Regex(@"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled)),
        ("UUID", new Regex(@"\b[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\b", RegexOptions.Compiled)),
        ("ProductKey", new Regex(@"\b([A-Z0-9]{5}-){4}[A-Z0-9]{5}\b", RegexOptions.Compiled)),
        ("Serial", new Regex(@"serial\s*(number|no\.?)?\s*[:=]|серийный номер\s*[:=]|\bs/n\s*[:=]|\bsn\s*[:=]",RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        ("IPv4", new Regex(@"\b(192\.168|172\.(1[6-9]|2\d|3[01]))\.\d{1,3}\.\d{1,3}\b", RegexOptions.Compiled)),
        ("UserPath", new Regex(@"[A-Za-z]:\\Users\\[^\\\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
    };

    private static readonly Lazy<HashSet<string>> OwnWords = new(() =>
        Strings.Keys.SelectMany(k => { var (ru, en) = Strings.Pair(k); return Regex.Split(ru + " " + en, @"\W+"); })
            .Where(w => w.Length > 0).Select(w => w.ToLowerInvariant()).ToHashSet());

    /// <summary>
    /// Секрет, который стоит искать: не короче 4 знаков и не обычное слово самой программы.
    /// Имя пользователя «User» на этом ПК иначе выкидывало бы слово «user» из подписей отчёта.
    /// </summary>
    public static bool IsSecret(string? s) =>
        s is not null && s.Trim().Length >= 4 && !OwnWords.Value.Contains(s.Trim().ToLowerInvariant());

    private static Regex SecretRegex(string s) =>
        new(@"(?<![\p{L}\p{N}])" + Regex.Escape(s.Trim()) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);

    /// <summary>Нарушения в тексте: имена шаблонов и встречи секретов (имя ПК, пользователя, серийники).</summary>
    public static IReadOnlyList<string> Find(string text, IEnumerable<string>? secrets = null)
    {
        var found = Forbidden.Where(f => f.Pattern.IsMatch(text)).Select(f => f.Name).ToList();
        foreach (var s in secrets ?? Array.Empty<string>())
            if (IsSecret(s) && SecretRegex(s).IsMatch(text))
                found.Add("secret:" + s.Trim().Length);
        return found;
    }

    /// <summary>Заменить встречи шаблонов и секретов на «***».</summary>
    public static string Redact(string text, IEnumerable<string>? secrets = null)
    {
        foreach (var (name, p) in Forbidden)
            if (name != "Serial") text = p.Replace(text, "***");
        foreach (var s in secrets ?? Array.Empty<string>())
            if (IsSecret(s)) text = SecretRegex(s).Replace(text, "***");
        return text;
    }

    /// <summary>Секреты этого ПК: имя компьютера, пользователя, домена.</summary>
    public static IReadOnlyList<string> LocalSecrets() =>
        new[] { Environment.MachineName, Environment.UserName, Environment.UserDomainName }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
}

/// <summary>Отчёт «мой ПК» текстом (Markdown) из тех же разделов, что в окне.</summary>
public static class ReportBuilder
{
    public static string Markdown(HardwareSnapshot snapshot, Lang lang, string version, DateTime date, IEnumerable<string>? secrets = null)
    {
        var sections = InfoSections.Build(snapshot, lang);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Strings.T("Report.Title", lang));
        sb.AppendLine();
        sb.AppendLine(Strings.T("Report.Intro", lang));
        sb.AppendLine();
        foreach (var sec in sections)
        {
            sb.Append("## ").AppendLine(Escape(sec.Title));
            sb.AppendLine();
            foreach (var n in sec.Notes) sb.Append("_").Append(Escape(n)).AppendLine("_").AppendLine();
            foreach (var g in sec.Groups)
            {
                if (g.Title is not null)
                {
                    sb.Append("**").Append(Escape(g.Title)).Append("**");
                    if (g.Badge is not null) sb.Append(" (").Append(Escape(g.Badge)).Append(')');
                    sb.AppendLine().AppendLine();
                }
                foreach (var r in g.Rows) sb.Append("- ").Append(Escape(r.Label)).Append(": ").AppendLine(Escape(r.Value));
                sb.AppendLine();
            }
        }
        sb.Append("---").AppendLine().AppendLine();
        sb.AppendLine(Strings.F("Report.Generated", lang, version) + ", " + Units.Date(date, lang));
        return Privacy.Redact(sb.ToString(), secrets);
    }

    /// <summary>Экранирование разметки Markdown в значениях (звёздочки, подчёркивания, решётки).</summary>
    public static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '*' or '_' or '`' or '[' or ']' or '#' or '|' or '<' or '>') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString().Replace("\r", " ").Replace("\n", " ");
    }
}
