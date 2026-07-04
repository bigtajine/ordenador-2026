using System.Text.RegularExpressions;

namespace Ordenador.Core;

/// <summary>Case-insensitive glob matcher supporting <c>*</c> and <c>?</c>, tolerant of / vs \ separators.</summary>
public sealed class Globs
{
    private readonly Regex[] _patterns;

    public Globs(IEnumerable<string> patterns) =>
        _patterns = patterns.Select(Compile).ToArray();

    public bool IsEmpty => _patterns.Length == 0;

    /// <summary>True if the (relative or absolute) path matches any pattern.</summary>
    public bool Matches(string path)
    {
        var norm = path.Replace('\\', '/');
        foreach (var re in _patterns)
            if (re.IsMatch(norm)) return true;
        return false;
    }

    private static Regex Compile(string pattern)
    {
        var p = pattern.Trim().Replace('\\', '/');
        var sb = new System.Text.StringBuilder();
        // If the pattern has no slash, match against the file name anywhere in the path.
        bool anchored = p.Contains('/');
        sb.Append(anchored ? "^" : "(^|/)");
        foreach (char c in p)
        {
            switch (c)
            {
                case '*': sb.Append("[^/]*"); break;
                case '?': sb.Append('.'); break;
                default: sb.Append(Regex.Escape(c.ToString())); break;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }
}
