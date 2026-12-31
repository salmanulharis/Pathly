using System.Globalization;
using System.Windows.Media;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Services;

namespace Pathly.ViewModels;

public enum StatusTone { Neutral, Success, Warning, Error }

public sealed class ResultItem(PathEntry entry) : Observable
{
    private static readonly CheckResult Pending = new(Availability.Checking);
    private ImageSource? _icon;
    private bool _iconRequested, _isCut;

    public PathEntry Entry { get; private set; } = entry;
    public CheckResult Result { get; private set; } = new(Availability.NotChecked);
    /// <summary>Identifies the latest check, so results from superseded checks are ignored.</summary>
    public int CheckId { get; private set; }

    /// <summary>On the clipboard as "cut": shown dimmed until it is pasted, as in Explorer.</summary>
    public bool IsCut { get => _isCut; set => Set(ref _isCut, value); }

    public Availability Status => Result.Status;
    public bool IsUrl => Entry.Kind == EntryKind.Url;
    public bool IsFolder => Status == Availability.Folder;
    public bool ExistsLocally => Entry.IsFileSystem && Status is Availability.Found or Availability.Folder;
    public bool IsMissingFile => Entry.IsFileSystem && Status == Availability.Missing;
    public bool IsDownloadable => IsUrl && Status == Availability.Online;
    public string FullText => Entry.Value;
    public bool IsOutsideBase => Entry.IsOutsideBase;
    /// <summary>For the tooltip: the whole location, and anything unusual about it.</summary>
    public string FullTip => Entry.IsOutsideBase ? $"{Entry.Value}\nEntered as {Entry.Original}, which leads outside the base folder."
        : ListFiles.HasPrivateParts(Entry) ? ListFiles.PublicForm(Entry) + "\nPrivate parts are hidden here." : Entry.Value;

    public string Name => Entry.Kind switch
    {
        EntryKind.Invalid => Entry.Original,
        EntryKind.Url => Result.RemoteName ?? (HttpProbeName is { Length: > 0 } n ? n : Entry.Url!.Host),
        _ => Path.GetFileName(Entry.Value) is { Length: > 0 } n ? n : Entry.Value,
    };

    private string HttpProbeName => HttpProbe.LastSegment(Entry.Url!);

    public string Location => Entry.Kind switch
    {
        EntryKind.Invalid => Entry.Problem ?? "",
        EntryKind.Url => Entry.Url!.Host + Uri.UnescapeDataString(Entry.Url.AbsolutePath[..(Entry.Url.AbsolutePath.LastIndexOf('/') + 1)].TrimEnd('/')),
        _ => Path.GetDirectoryName(Entry.Value) ?? "",
    };

    public string SizeText => FormatSize(Result.Size);
    public string ModifiedText => Result.Modified?.ToString("g", CultureInfo.CurrentCulture) ?? "";
    public string StatusTip => Result.Detail ?? StatusText;

    public string StatusText => Status switch
    {
        Availability.NotChecked => "Not checked",
        Availability.Checking => "Checking",
        Availability.Found => "Found",
        Availability.Folder => "Folder",
        Availability.Online => "Online",
        Availability.Missing => "Missing",
        Availability.AccessDenied => "Access denied",
        Availability.AuthenticationRequired => "Authentication required",
        Availability.InvalidPath => "Invalid path",
        Availability.DriveUnavailable => "Drive unavailable",
        Availability.NetworkUnavailable => "Network unavailable",
        Availability.TimedOut => "Timed out",
        _ => "Error",
    };

    public string StatusLabel => IsOutsideBase ? StatusText + "  ·  outside base" : Entry.NeedsBase ? "Needs base folder" : StatusText;

    public StatusTone Tone => Status switch
    {
        Availability.Found or Availability.Folder or Availability.Online => StatusTone.Success,
        Availability.Missing or Availability.InvalidPath or Availability.Error => StatusTone.Error,
        Availability.Checking or Availability.NotChecked => StatusTone.Neutral,
        _ => StatusTone.Warning,
    };

    /// <summary>Segoe Fluent Icons glyph, so status never relies on colour alone.</summary>
    public string StatusGlyph => Status switch
    {
        Availability.Found => "\uE73E",
        Availability.Folder => "\uE8B7",
        Availability.Online => "\uE774",
        Availability.Missing or Availability.InvalidPath => "\uE711",
        Availability.AccessDenied or Availability.AuthenticationRequired => "\uE72E",
        Availability.DriveUnavailable => "\uEDA2",
        Availability.NetworkUnavailable => "\uF384",
        Availability.TimedOut or Availability.Checking => "\uE823",
        Availability.NotChecked => "\uE738",
        _ => "\uE7BA",
    };

    /// <summary>Requested only when a row becomes visible.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_iconRequested || Status is Availability.Checking or Availability.NotChecked || Entry.Kind == EntryKind.Invalid) return _icon;
            _iconRequested = true;
            var path = IsUrl ? Name : Entry.Value;
            var ownIcon = Status == Availability.Found && Entry.Kind == EntryKind.LocalPath &&
                Path.GetExtension(path).ToUpperInvariant() is ".EXE" or ".ICO" && !Result.IsOnlineOnly && // reading a cloud file would download it
                FileSystemProbe.GetDriveType(path) == DriveType.Fixed;
            return _icon = IconService.Get(path, IsFolder, ownIcon, image => { _icon = image; Raise(nameof(Icon)); });
        }
    }

    public int BeginCheck()
    {
        CheckId++;
        Apply(Pending);
        return CheckId;
    }

    /// <summary>Sets up a check without firing PropertyChanged, for batch operations that refresh the view once after.</summary>
    public int BeginCheckSilent()
    {
        CheckId++;
        Result = Result with { Status = Availability.Checking, Detail = null };
        return CheckId;
    }

    public void Apply(CheckResult result)
    {
        // Keep the previous details while rechecking so rows don't flicker.
        Result = result.Status == Availability.Checking ? Result with { Status = Availability.Checking, Detail = null } : result;
        if (result.Status != Availability.Checking) _iconRequested = false;
        Raise(null);
    }

    public void CancelCheck()
    {
        CheckId++;
        Apply(new CheckResult(Availability.NotChecked, "The check was stopped."));
    }

    /// <summary>The same place entered differently, for example as a relative path.</summary>
    public void Adopt(PathEntry entry)
    {
        if (Entry == entry) return;
        Entry = entry;
        Raise(null);
    }

    public void MoveTo(string path)
    {
        Entry = InputParser.FromPath(path);
        Raise(null);
    }

    public static string FormatSize(long? bytes)
    {
        if (bytes is not { } value) return "";
        if (value < 1024) return $"{value} B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double scaled = value;
        var unit = -1;
        do { scaled /= 1024; unit++; } while (scaled >= 1023.95 && unit < units.Length - 1);
        return scaled.ToString(scaled < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
