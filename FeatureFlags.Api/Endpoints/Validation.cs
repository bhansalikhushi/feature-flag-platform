using System.Text.RegularExpressions;

namespace FeatureFlags.Api.Endpoints;

public static partial class Validation
{
    // Keys appear in URLs and SDK calls, so keep them simple and predictable.
    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();

    public static bool IsValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= 100 && KeyPattern().IsMatch(key);

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200;
}
