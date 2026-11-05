using System.Text.RegularExpressions;

namespace Adenvo.Frame.Core.Model;

/// <summary>Stable object IDs: "&lt;prefix&gt;_&lt;12 hex&gt;". IDs never change once assigned.</summary>
public static partial class Ids
{
    public static string New(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 13)];

    public static bool IsWellFormed(string? id) => id is not null && IdPattern().IsMatch(id);

    [GeneratedRegex("^[a-z]{2,8}_[0-9a-f]{12}$")]
    private static partial Regex IdPattern();
}
