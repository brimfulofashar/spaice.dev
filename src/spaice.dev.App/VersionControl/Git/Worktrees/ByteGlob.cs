using System.Text;

namespace VersionControl.Git;

// Match bytes, including '/'. The caller decides where path components
// begin and end. Keep the last star as a restart point.
internal static class ByteGlob
{
    internal static bool Matches(ReadOnlySpan<byte> name, ReadOnlySpan<byte> pattern, CancellationToken token,
        bool ignoreCase = false)
    {
        int n = 0, p = 0, star = -1, restart = 0;
        while (n < name.Length)
        {
            token.ThrowIfCancellationRequested();
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = ++p;
                restart = n;
            }
            else if (p < pattern.Length && MatchesByte(name[n], pattern, ref p, ignoreCase))
                n++;
            else if (star >= 0)
            {
                p = star;
                n = ++restart;
            }
            else
                return false;
        }
        return !pattern[p..].ContainsAnyExcept((byte)'*');
    }

    // A slash inside a bracket expression is a member of the class. Use
    // the same parser here and when matching, including escapes and [:class:].
    internal static byte[][] PathComponents(string path)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(path);
        var parts = new List<byte[]>();
        int start = 0;
        for (int i = 0; i < bytes.Length;)
        {
            bool escaped = bytes[i] == '\\' && i + 1 < bytes.Length && bytes[i + 1] == '/';
            if (!escaped && bytes[i] != '/')
            {
                MatchesByte(0, bytes, ref i, false);
                continue;
            }
            Add(i, escaped);
            i += escaped ? 2 : 1;
            start = i;
        }
        Add(bytes.Length, false);
        return parts.ToArray();

        void Add(int end, bool escaped)
        {
            if (end - start >= 2 && !bytes.AsSpan(start, end - start).ContainsAnyExcept((byte)'*'))
            {
                // Only an unescaped separator lets **/ skip all directories.
                if (escaped) parts.Add("*"u8.ToArray());
                parts.Add("**"u8.ToArray());
            }
            else parts.Add(bytes[start..end]);
        }
    }

    // Git folds ASCII literals and the input byte. Ranges and POSIX
    // character classes must retain their original spelling.
    private static byte Fold(byte c) => char.IsAsciiLetterUpper((char)c) ? (byte)(c | 32) : c;

    private static bool MatchesByte(byte value, ReadOnlySpan<byte> pattern, ref int index, bool ignoreCase)
    {
        if (ignoreCase) value = Fold(value);
        byte c = pattern[index++];
        if (c == '?')
            return true;
        if (c == '\\')
            return index < pattern.Length && pattern[index++] == value;
        if (c != '[')
            return (ignoreCase ? Fold(c) : c) == value;

        bool negate = index < pattern.Length && pattern[index] is (byte)'!' or (byte)'^';
        if (negate)
            index++;
        bool matched = false;
        int start = index;
        while (index < pattern.Length)
        {
            if (index > start && pattern[index] == ']')
            {
                index++;
                return matched != negate;
            }
            if (pattern[index..].StartsWith("[:"u8))
            {
                int end = pattern[(index + 2)..].IndexOf(":]"u8);
                if (end < 0)
                    return false;
                matched |= InClass(value, pattern.Slice(index + 2, end), ignoreCase);
                index += end + 4;
                continue;
            }
            byte lower = NextLiteral(pattern, ref index);
            matched |= value == lower;
            if (index + 1 < pattern.Length && pattern[index] == '-' && pattern[index + 1] != ']')
            {
                index++;
                byte upper = NextLiteral(pattern, ref index);
                matched |= value >= lower && value <= upper;
                if (ignoreCase && char.IsAsciiLetterLower((char)value))
                {
                    int capital = value - 32;
                    matched |= capital >= lower && capital <= upper;
                }
            }
        }
        return false;
    }

    private static byte NextLiteral(ReadOnlySpan<byte> pattern, ref int index)
    {
        if (pattern[index] == '\\' && index + 1 < pattern.Length)
            index++;
        return pattern[index++];
    }

    private static bool InClass(byte value, ReadOnlySpan<byte> name, bool ignoreCase) => Encoding.ASCII.GetString(name) switch
    {
        "alnum" => char.IsAsciiLetterOrDigit((char)value),
        "alpha" => char.IsAsciiLetter((char)value),
        "blank" => value is 9 or 32,
        "cntrl" => value is < 32 or 127,
        "digit" => char.IsAsciiDigit((char)value),
        "graph" => value is > 32 and < 127,
        "lower" => char.IsAsciiLetterLower((char)value),
        "print" => value is >= 32 and < 127,
        "punct" => value is > 32 and < 127 && !char.IsAsciiLetterOrDigit((char)value),
        "space" => value is 32 or >= 9 and <= 13,
        "upper" => ignoreCase ? char.IsAsciiLetter((char)value) : char.IsAsciiLetterUpper((char)value),
        "xdigit" => char.IsAsciiHexDigit((char)value),
        _ => throw new NotSupportedException("Unknown pattern character class.")
    };
}
