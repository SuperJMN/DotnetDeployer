using System.Text;
using System.Text.RegularExpressions;

namespace DotnetDeployer.Domain;

/// <summary>
/// Shell wildcard patterns as fnmatch reads them without flags, the way AppImageUpdate matches release assets:
/// <c>*</c> matches any text, <c>?</c> one character, <c>[...]</c> one of a set (<c>!</c> or <c>^</c> negates it)
/// and <c>\</c> takes the next character literally.
/// </summary>
public static class FileNamePattern
{
    public static bool IsMatch(string pattern, string name)
    {
        return Regex.IsMatch(name, "^" + ToRegex(pattern) + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    private static string ToRegex(string pattern)
    {
        var regex = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '*':
                    regex.Append(".*");
                    break;
                case '?':
                    regex.Append('.');
                    break;
                case '\\' when i + 1 < pattern.Length:
                    i++;
                    regex.Append(Regex.Escape(pattern[i].ToString()));
                    break;
                case '[' when FindSetEnd(pattern, i) is var end and > 0:
                    regex.Append(SetToRegex(pattern.Substring(i + 1, end - i - 1)));
                    i = end;
                    break;
                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        return regex.ToString();
    }

    private static int FindSetEnd(string pattern, int start)
    {
        var i = start + 1;
        if (i < pattern.Length && pattern[i] is '!' or '^')
        {
            i++;
        }

        // A ']' right after the opening (or the negation) belongs to the set
        if (i < pattern.Length && pattern[i] == ']')
        {
            i++;
        }

        while (i < pattern.Length && pattern[i] != ']')
        {
            i++;
        }

        return i < pattern.Length ? i : -1;
    }

    private static string SetToRegex(string set)
    {
        var negated = set.Length > 0 && set[0] is '!' or '^';
        var members = negated ? set[1..] : set;
        var regex = new StringBuilder(negated ? "[^" : "[");
        for (var i = 0; i < members.Length; i++)
        {
            var c = members[i];
            if (c == '-' && i > 0 && i < members.Length - 1)
            {
                regex.Append('-');
            }
            else
            {
                regex.Append(c is '\\' or ']' or '[' or '^' or '-' ? "\\" + c : c.ToString());
            }
        }

        return regex.Append(']').ToString();
    }
}
