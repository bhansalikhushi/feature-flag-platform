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

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static Dictionary<string, string[]> Credentials(string? email, string? password)
    {
        var errors = new Dictionary<string, string[]>();
        if (email is null || email.Length > 320 || !EmailPattern().IsMatch(email.Trim()))
            errors["email"] = ["A valid email is required."];
        if (password is not { Length: >= 12 and <= 128 })
            errors["password"] = ["Password must be 12 to 128 characters."];
        return errors;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+$")]
    private static partial Regex EmailPattern();
}
