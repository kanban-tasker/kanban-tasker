using System.Text;

namespace KanbanTasker.DataAccess.SharedState;

/// <summary>Describes only configured schema authority, without exposing unrelated startup values.</summary>
public static class PostgresStartupOptionsAuthority
{
    public static string? ResolveOptions(string? explicitOptions, string? inheritedOptions) =>
        explicitOptions ?? inheritedOptions;

    public static PostgresConfiguredSearchPath DescribeSearchPath(string? nativeSearchPath, string? effectiveOptions)
    {
        // Npgsql sends a nonempty native path separately; PostgreSQL applies it after command-line options.
        if (nativeSearchPath is { Length: > 0 })
            return new(nativeSearchPath, false);

        var tokens = SplitOptions(effectiveOptions ?? string.Empty);
        string? searchPath = null;

        for (var index = 0; index < tokens.Count; index++)
        {
            var assignment = ReadNamedAssignment(tokens, ref index);
            var separator = assignment.IndexOf('=');
            if (separator < 1)
                throw AmbiguousOptions();

            if (IsSearchPathName(assignment.AsSpan(0, separator)))
                searchPath = assignment[(separator + 1)..];
        }

        return new(searchPath ?? string.Empty, searchPath == string.Empty);
    }

    private static string ReadNamedAssignment(IReadOnlyList<string> tokens, ref int index)
    {
        var token = tokens[index];
        if (token == "-c")
        {
            index++;
            if (index >= tokens.Count)
                throw AmbiguousOptions();

            return tokens[index];
        }

        if (token.StartsWith("-c", StringComparison.Ordinal) || token.StartsWith("--", StringComparison.Ordinal))
            return token[2..];

        // Do not clone getopt or silently overlook clustered switches that can contain a schema change.
        throw AmbiguousOptions();
    }

    private static IReadOnlyList<string> SplitOptions(string options)
    {
        var tokens = new List<string>();
        var index = 0;

        while (index < options.Length)
        {
            if (IsOptionWhitespace(options[index]))
            {
                index++;
                continue;
            }

            tokens.Add(ReadToken(options, ref index));
        }

        return tokens;
    }

    private static string ReadToken(string options, ref int index)
    {
        var token = new StringBuilder();

        while (index < options.Length && !IsOptionWhitespace(options[index]))
        {
            var character = options[index++];
            if (character == '\\')
            {
                if (index < options.Length)
                    token.Append(options[index++]);

                continue;
            }

            // pg_split_opts treats quotes as ordinary characters, not shell quoting.
            token.Append(character);
        }

        return token.ToString();
    }

    private static bool IsSearchPathName(ReadOnlySpan<char> name)
    {
        const string expected = "search_path";
        if (name.Length != expected.Length)
            return false;

        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (character is >= 'A' and <= 'Z')
                character = (char)(character + ('a' - 'A'));

            if (character == '-')
                character = '_';

            if (character != expected[index])
                return false;
        }

        return true;
    }

    private static bool IsOptionWhitespace(char value) => value is ' ' or '\t' or '\r' or '\n' or '\f' or '\v';

    private static InvalidOperationException AmbiguousOptions() => new(
        "PostgreSQL configured schema authority requires named startup settings or an explicit Search Path. Use -c name=value or --name=value.");
}

public readonly record struct PostgresConfiguredSearchPath(string Value, bool IsExplicitlyEmpty);
