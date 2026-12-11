namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
///   Streams table data out of a plain-text PostgreSQL dump (the default <c>pg_dump</c> output format that uses
///   <c>COPY ... FROM stdin;</c> blocks) without needing to restore it into a database
/// </summary>
public static class PostgresDumpReader
{
    private const string CopyPrefix = "COPY ";
    private const string CopySuffix = " FROM stdin;";
    private const string EndOfData = "\\.";

    /// <summary>
    ///   Reads the given dump and calls the handler for each row of the tables it is interested in
    /// </summary>
    /// <param name="path">Path to the dump file</param>
    /// <param name="handlers">
    ///   Handlers keyed by table name without schema (for example <c>page</c>). Other tables are skipped.
    /// </param>
    /// <param name="cancellationToken">Cancellation</param>
    public static async Task ReadTables(string path, IReadOnlyDictionary<string, Action<PostgresDumpRow>> handlers,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        await ReadTables(reader, handlers, cancellationToken);
    }

    public static async Task ReadTables(TextReader reader,
        IReadOnlyDictionary<string, Action<PostgresDumpRow>> handlers, CancellationToken cancellationToken)
    {
        Action<PostgresDumpRow>? currentHandler = null;
        Dictionary<string, int>? currentColumns = null;
        bool inCopy = false;
        long lineNumber = 0;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            ++lineNumber;

            if (!inCopy)
            {
                if (!line.StartsWith(CopyPrefix, StringComparison.Ordinal) ||
                    !line.EndsWith(CopySuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                inCopy = true;
                var (table, columns) = ParseCopyHeader(line, lineNumber);

                if (handlers.TryGetValue(table, out currentHandler))
                {
                    currentColumns = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < columns.Count; ++i)
                        currentColumns[columns[i]] = i;
                }
                else
                {
                    currentHandler = null;
                    currentColumns = null;
                }

                continue;
            }

            if (line == EndOfData)
            {
                inCopy = false;
                currentHandler = null;
                currentColumns = null;
                continue;
            }

            // Data for a table that is not wanted is skipped without parsing it
            if (currentHandler == null || currentColumns == null)
                continue;

            var fields = SplitRow(line);

            if (fields.Length != currentColumns.Count)
            {
                throw new FormatException(
                    $"Row on line {lineNumber} has {fields.Length} fields but {currentColumns.Count} were expected");
            }

            currentHandler(new PostgresDumpRow(currentColumns, fields));
        }

        if (inCopy)
            throw new FormatException("Dump ended in the middle of a COPY block, is the file truncated?");
    }

    /// <summary>
    ///   Splits a single COPY text format row into unescaped fields. <c>\N</c> is returned as null.
    /// </summary>
    public static string?[] SplitRow(string line)
    {
        var parts = line.Split('\t');
        var result = new string?[parts.Length];

        for (int i = 0; i < parts.Length; ++i)
        {
            result[i] = parts[i] == "\\N" ? null : Unescape(parts[i]);
        }

        return result;
    }

    public static string Unescape(string field)
    {
        if (!field.Contains('\\'))
            return field;

        var builder = new StringBuilder(field.Length);

        for (int i = 0; i < field.Length; ++i)
        {
            var character = field[i];

            if (character != '\\' || i + 1 >= field.Length)
            {
                builder.Append(character);
                continue;
            }

            var next = field[++i];

            switch (next)
            {
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'v':
                    builder.Append('\v');
                    break;
                case 'x':
                {
                    // One or two hex digits
                    int length = 0;
                    while (length < 2 && i + 1 + length < field.Length && Uri.IsHexDigit(field[i + 1 + length]))
                        ++length;

                    if (length == 0)
                    {
                        builder.Append(next);
                        break;
                    }

                    builder.Append((char)int.Parse(field.AsSpan(i + 1, length), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture));
                    i += length;
                    break;
                }

                case >= '0' and <= '7':
                {
                    // One to three octal digits
                    int value = next - '0';
                    int length = 1;
                    while (length < 3 && i + 1 < field.Length && field[i + 1] is >= '0' and <= '7')
                    {
                        value = value * 8 + (field[++i] - '0');
                        ++length;
                    }

                    builder.Append((char)value);
                    break;
                }

                default:
                    // Any other escaped character (including the backslash itself) is taken literally
                    builder.Append(next);
                    break;
            }
        }

        return builder.ToString();
    }

    private static (string Table, List<string> Columns) ParseCopyHeader(string line, long lineNumber)
    {
        // Format: COPY schema.table (col1, col2) FROM stdin;
        var body = line.Substring(CopyPrefix.Length, line.Length - CopyPrefix.Length - CopySuffix.Length);

        var columnsStart = body.IndexOf('(');
        var columnsEnd = body.LastIndexOf(')');

        if (columnsStart < 0 || columnsEnd < columnsStart)
            throw new FormatException($"Unrecognized COPY statement on line {lineNumber}");

        var name = body[..columnsStart].Trim();

        // Strip the schema
        var schemaSeparator = name.LastIndexOf('.');
        if (schemaSeparator >= 0)
            name = name[(schemaSeparator + 1)..];

        var columns = new List<string>();
        foreach (var column in body[(columnsStart + 1)..columnsEnd].Split(','))
        {
            columns.Add(column.Trim().Trim('"'));
        }

        return (name.Trim('"'), columns);
    }
}
