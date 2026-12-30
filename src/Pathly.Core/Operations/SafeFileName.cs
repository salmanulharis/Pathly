using System.Text;
using System.Text.RegularExpressions;

namespace Pathly.Core.Operations;

/// <summary>Makes a server-supplied name safe to create on Windows. The result never contains a path.</summary>
public static partial class SafeFileName
{
    private const int MaxLength = 180;

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(COM|LPT)[0-9¹²³])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();

    public static string From(string? name)
    {
        name = (name ?? "").Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            // Direction overrides can disguise an extension ("exe.pdf"), so drop invisible formatting outright.
            if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) continue;
            sb.Append(c < 32 || "<>:\"|?*".Contains(c) ? '_' : c);
        }
        var clean = sb.ToString().TrimEnd('.', ' ').TrimStart();
        if (clean.Length == 0) return "download";
        if (ReservedName().IsMatch(clean)) clean = "_" + clean;
        if (clean.Length > MaxLength)
        {
            var extension = Path.GetExtension(clean);
            if (extension.Length > 20) extension = "";
            var cut = MaxLength - extension.Length;
            if (char.IsHighSurrogate(clean[cut - 1])) cut--;
            clean = clean[..cut].TrimEnd('.', ' ') + extension;
        }
        return clean;
    }
}
