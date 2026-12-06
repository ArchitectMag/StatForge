using System.Globalization;
using System.Text;

namespace StatForge.Stats.Syntax;

public enum TokenKind { Identifier, Number, String, Punct, End }

public readonly record struct Token(TokenKind Kind, string Text, double Number = 0)
{
    public bool Is(string text) => (Kind is TokenKind.Identifier or TokenKind.Punct) && string.Equals(Text, text, StringComparison.OrdinalIgnoreCase);
    public bool IsPunct(string p) => Kind == TokenKind.Punct && Text == p;
    public override string ToString() => Kind == TokenKind.String ? $"'{Text}'" : Text;
}

public sealed class SyntaxException(string message) : Exception(message);

/// <summary>Tokenizer for SPSS command syntax.</summary>
public static class Lexer
{
    public static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }
            if (c is '\'' or '"')
            {
                var sb = new StringBuilder();
                char q = c;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == q)
                    {
                        if (i + 1 < text.Length && text[i + 1] == q) { sb.Append(q); i += 2; continue; }
                        i++;
                        break;
                    }
                    sb.Append(text[i++]);
                }
                // SPSS joins 'a' + 'b' string continuation.
                if (tokens.Count >= 2 && tokens[^1].IsPunct("+") && tokens[^2].Kind == TokenKind.String)
                {
                    var prev = tokens[^2];
                    tokens.RemoveRange(tokens.Count - 2, 2);
                    tokens.Add(new Token(TokenKind.String, prev.Text + sb));
                }
                else tokens.Add(new Token(TokenKind.String, sb.ToString()));
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                int start = i;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                if (i < text.Length && (text[i] is 'e' or 'E') && i + 1 < text.Length &&
                    (char.IsDigit(text[i + 1]) || ((text[i + 1] is '+' or '-') && i + 2 < text.Length && char.IsDigit(text[i + 2]))))
                {
                    i += 2;
                    while (i < text.Length && char.IsDigit(text[i])) i++;
                }
                string num = text[start..i];
                // A trailing period is the command terminator, not part of the number.
                if (num.EndsWith('.') && num.Count(ch => ch == '.') > 1) { num = num[..^1]; i--; }
                tokens.Add(new Token(TokenKind.Number, num, double.Parse(num, CultureInfo.InvariantCulture)));
                continue;
            }
            if (char.IsLetter(c) || c is '@' or '#' or '$' or '_')
            {
                int start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '@' or '#' or '$')) i++;
                // Identifiers cannot end with a period (that is a terminator).
                while (i > start + 1 && text[i - 1] == '.') i--;
                string id = text[start..i];
                // T-TEST, NPAR TESTS etc: hyphenated keywords.
                // Only at the start of a command or subcommand, so "k-m" in an expression stays a subtraction.
                bool keywordPosition = tokens.Count == 0 || tokens[^1].IsPunct("/");
                if (keywordPosition && i < text.Length - 1 && text[i] == '-' && char.IsLetter(text[i + 1]) &&
                    (id.Equals("T", StringComparison.OrdinalIgnoreCase) || id.Equals("K", StringComparison.OrdinalIgnoreCase) ||
                     id.Equals("M", StringComparison.OrdinalIgnoreCase) || id.Equals("J", StringComparison.OrdinalIgnoreCase)))
                {
                    int s2 = ++i;
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                    id = id + "-" + text[s2..i];
                }
                tokens.Add(new Token(TokenKind.Identifier, id));
                continue;
            }
            string two = i + 1 < text.Length ? text.Substring(i, 2) : "";
            if (two is "<=" or ">=" or "~=" or "<>" or "**")
            {
                tokens.Add(new Token(TokenKind.Punct, two));
                i += 2;
                continue;
            }
            tokens.Add(new Token(TokenKind.Punct, c.ToString()));
            i++;
        }
        return tokens;
    }
}

/// <summary>
/// Splits a syntax file into commands. A command ends with a period at the end of a line
/// (interactive syntax rules), or at a blank line. Comment commands (* ... . and COMMENT) are dropped.
/// </summary>
public static class CommandSplitter
{
    public static List<string> Split(string text)
    {
        var commands = new List<string>();
        var current = new StringBuilder();
        bool inQuote = false;
        char quote = '\0';
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // Inline data: the lines between BEGIN DATA and END DATA are one command, "BEGIN DATA\n<lines>".
        StringBuilder? data = null;
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            if (data != null)
            {
                if (IsDataLine(line, "END"))
                {
                    commands.Add("BEGIN DATA\n" + data.ToString().TrimEnd('\n', '\r'));
                    data = null;
                }
                else data.Append(line).Append('\n');
                continue;
            }
            if (!inQuote && IsDataLine(line, "BEGIN"))
            {
                Flush();
                data = new StringBuilder();
                continue;
            }
            if (!inQuote && line.Trim().Length == 0)
            {
                Flush();
                continue;
            }
            // Track quotes across the line to know whether the final period is inside a string.
            foreach (char c in line)
            {
                if (inQuote) { if (c == quote) inQuote = false; }
                else if (c is '\'' or '"') { inQuote = true; quote = c; }
            }
            current.AppendLine(line);
            if (!inQuote && line.EndsWith('.')) Flush();
        }
        Flush();
        if (data != null) commands.Add("BEGIN DATA\n" + data.ToString().TrimEnd('\n', '\r'));
        return commands;

        static bool IsDataLine(string line, string first)
        {
            var parts = line.Trim().TrimEnd('.').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 && parts[0].Equals(first, StringComparison.OrdinalIgnoreCase) && parts[1].Equals("DATA", StringComparison.OrdinalIgnoreCase);
        }

        void Flush()
        {
            string cmd = current.ToString().Trim();
            current.Clear();
            if (cmd.Length == 0) return;
            if (cmd.EndsWith('.')) cmd = cmd[..^1].TrimEnd();
            if (cmd.StartsWith('*') || cmd.StartsWith("COMMENT", StringComparison.OrdinalIgnoreCase)) return;
            commands.Add(cmd);
        }
    }
}
