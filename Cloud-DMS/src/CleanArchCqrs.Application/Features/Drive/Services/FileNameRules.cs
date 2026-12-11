using System.Text;
using System.Text.RegularExpressions;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Naming and conflict resolution rules for file names.
/// </summary>
public static partial class FileNameRules
{
    private static readonly Regex ExistingSuffixRegex = new(@"^(.*?)\s*\((\d+)\)$", RegexOptions.Compiled);

    /// <summary>
    /// Normalizes Unicode to NFC, strips any directory components, and replaces invalid file name chars.
    /// </summary>
    public static string NormalizeAndSanitize(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return "unnamed_file";

        var normalized = fileName.Trim().Normalize(NormalizationForm.FormC);
        var leafName = Path.GetFileName(normalized);
        var safeName = string.Join("_", leafName.Split(Path.GetInvalidFileNameChars())).Trim();
        return string.IsNullOrWhiteSpace(safeName) ? "unnamed_file" : safeName;
    }

    /// <summary>
    /// Returns a free name based on <paramref name="fileName"/> that does not conflict
    /// with any existing sibling in <paramref name="existingNames"/> (case-insensitive, NFC-normalized comparison).
    /// Follows the standard pattern: "name (1).ext", "name (2).ext", etc.
    /// </summary>
    public static string AutoRenameCandidate(string fileName, IEnumerable<string> existingNames)
    {
        var normalizedInput = NormalizeAndSanitize(fileName);
        var set = new HashSet<string>(
            existingNames.Select(n => (n ?? string.Empty).Trim().Normalize(NormalizationForm.FormC)),
            StringComparer.OrdinalIgnoreCase);

        if (!set.Contains(normalizedInput)) return normalizedInput;

        var ext = Path.GetExtension(normalizedInput);
        var baseName = Path.GetFileNameWithoutExtension(normalizedInput);

        var match = ExistingSuffixRegex.Match(baseName);
        var cleanBaseName = match.Success ? match.Groups[1].Value.Trim() : baseName;
        var startCounter = match.Success && int.TryParse(match.Groups[2].Value, out var c) ? c + 1 : 1;

        var counter = startCounter;
        while (true)
        {
            var candidate = $"{cleanBaseName} ({counter}){ext}";
            if (!set.Contains(candidate))
            {
                return candidate;
            }
            counter++;
        }
    }
}
