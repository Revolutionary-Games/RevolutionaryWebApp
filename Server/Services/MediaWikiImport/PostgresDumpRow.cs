namespace RevolutionaryWebApp.Server.Services.MediaWikiImport;

using System;
using System.Collections.Generic;
using System.Globalization;

/// <summary>
///   A single row from <see cref="PostgresDumpReader"/>
/// </summary>
public readonly struct PostgresDumpRow
{
    private readonly IReadOnlyDictionary<string, int> columns;
    private readonly string?[] fields;

    public PostgresDumpRow(IReadOnlyDictionary<string, int> columns, string?[] fields)
    {
        this.columns = columns;
        this.fields = fields;
    }

    public string? this[string column] => fields[columns[column]];

    public bool HasColumn(string column)
    {
        return columns.ContainsKey(column);
    }

    /// <summary>
    ///   Gets the value of the first of the given columns that exists in the table. Useful when reading dumps of
    ///   different software versions that have renamed columns.
    /// </summary>
    /// <returns>The value or null if the value is null or none of the columns exist</returns>
    public string? FirstExisting(params string[] candidates)
    {
        foreach (var column in candidates)
        {
            if (columns.TryGetValue(column, out var index))
                return fields[index];
        }

        return null;
    }

    public string Required(string column)
    {
        return this[column] ?? throw new FormatException($"Column {column} is unexpectedly null");
    }

    public long GetLong(string column)
    {
        return long.Parse(Required(column), NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    public int GetInt(string column)
    {
        return int.Parse(Required(column), NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    public DateTime GetTimestamp(string column)
    {
        return PostgresTimestamp.Parse(Required(column));
    }
}
