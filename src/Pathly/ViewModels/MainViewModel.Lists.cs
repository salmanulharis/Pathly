using System.Collections.ObjectModel;
using System.Windows.Input;
using Pathly.Core.Checking;
using Pathly.Core.Input;
using Pathly.Services;

namespace Pathly.ViewModels;

/// <summary>Quick actions, import and export, and preferences.</summary>
public sealed partial class MainViewModel
{
    private const int MaxRecentDestinations = 8;

    // Supplied by the window. Each returns null or nothing if the user cancels.
    public Func<string, string, string?> PickSaveFile { get; set; } = (_, _) => null;
    public Func<string?> PickTextFile { get; set; } = () => null;
    public Func<string, IReadOnlyList<string>> PickFolders { get; set; } = _ => [];
    public Func<IReadOnlyList<string>> PickFiles { get; set; } = () => [];
    /// <summary>Registers the shortcut with Windows, or removes it when null. Returns false if it is taken.</summary>
    public Func<string?, bool> ApplyShortcut { get; set; } = _ => true;

    public Command BrowseFiles { get; private set; } = null!;
    public Command BrowseFolder { get; private set; } = null!;
    public Command SelectAvailable { get; private set; } = null!;
    public Command SelectMissing { get; private set; } = null!;
    public Command InvertSelection { get; private set; } = null!;
    public Command CopyFoundFiles { get; private set; } = null!;
    public Command CopyFoundPaths { get; private set; } = null!;
    public Command CopyMissingPaths { get; private set; } = null!;
    public Command CopyAllNames { get; private set; } = null!;
    public Command RecheckAll { get; private set; } = null!;
    public Command RecheckFailed { get; private set; } = null!;
    public Command RecheckSelected { get; private set; } = null!;
    public Command RemoveMissing { get; private set; } = null!;
    public Command RemoveSelected { get; private set; } = null!;
    public Command LocateAllMissing { get; private set; } = null!;
    public Command LocateSelected { get; private set; } = null!;
    public Command Import { get; private set; } = null!;
    public Command ExportCsv { get; private set; } = null!;
    public Command ExportText { get; private set; } = null!;
    public Command ExportSelectedCsv { get; private set; } = null!;
    public Command ExportSelectedText { get; private set; } = null!;
    public Command ClearDestinations { get; private set; } = null!;
    public Command ResetPreferences { get; private set; } = null!;

    // Quick actions work on what the filter and search currently show, and say how many items that is.
    private int _scopeFiles, _scopeMissing, _scopeMissingFiles, _scopeAvailable, _scopeFailed;
    private IEnumerable<ResultItem> Scope => View.Cast<ResultItem>();
    private static bool IsAvailable(ResultItem i) => i.ExistsLocally || i.IsDownloadable;
    private static bool IsFailed(ResultItem i) => !IsAvailable(i) && i.Status is not (Availability.Checking or Availability.InvalidPath);

    public string SelectAvailableText => $"Select available ({_scopeAvailable:N0})";
    public string SelectMissingText => $"Select missing ({_scopeMissing:N0})";
    public string CopyFoundFilesText => $"Copy found files ({_scopeFiles:N0})";
    public string CopyFoundPathsText => $"Copy available paths as text ({_scopeAvailable:N0})";
    public string CopyMissingPathsText => $"Copy missing paths as text ({_scopeMissing:N0})";
    public string RecheckFailedText => $"Recheck unavailable ({_scopeFailed:N0})";
    public string RemoveMissingText => $"Remove missing from list ({_scopeMissing:N0})";
    public string LocateMissingText => $"Locate missing files… ({_scopeMissingFiles:N0})";
    public string ScopeNote => View.Count == Items.Count ? "" : $"Applies to the {View.Count:N0} shown";

    private void CreateListCommands()
    {
        void Request(IEnumerable<ResultItem> items) => SelectionRequested?.Invoke(items.ToList());
        BrowseFiles = new(() => { if (PickFiles() is { Count: > 0 } files) _ = AddLines(files, alwaysCheck: true); });
        BrowseFolder = new(() => { if (PickFolders("Choose folders to check") is { Count: > 0 } folders) _ = AddLines(folders, alwaysCheck: true); });
        SelectAvailable = Add(new(() => Request(Scope.Where(IsAvailable)), () => _scopeAvailable > 0));
        SelectMissing = Add(new(() => Request(Scope.Where(i => i.Status == Availability.Missing)), () => _scopeMissing > 0));
        InvertSelection = Add(new(() => { var now = Selection.ToHashSet(); Request(Scope.Where(i => !now.Contains(i))); }, () => View.Count > 0));
        CopyFoundFiles = Add(new(() => PutOnClipboard(Scope.Where(i => i.Entry.IsFileSystem && i.Status == Availability.Found), cut: false), () => _scopeFiles > 0));
        CopyFoundPaths = Add(new(() => CopyText(Scope.Where(IsAvailable).Select(i => i.FullText), "available path", "available paths"), () => _scopeAvailable > 0));
        CopyMissingPaths = Add(new(() => CopyText(Scope.Where(i => i.Status == Availability.Missing).Select(i => i.FullText), "missing path", "missing paths"), () => _scopeMissing > 0));
        CopyAllNames = Add(new(() => CopyText(Scope.Select(i => i.Name), "name", "names"), () => View.Count > 0));
        RecheckAll = Add(new(() => StartCheck(Items), () => Items.Count > 0));
        RecheckFailed = Add(new(() => StartCheck(Scope.Where(IsFailed).ToList()), () => _scopeFailed > 0));
        RecheckSelected = Add(new(() => StartCheck(Selection), () => Selection.Count > 0));
        RemoveMissing = Add(new(() => RemoveFromList(Scope.Where(i => i.Status == Availability.Missing)), () => _scopeMissing > 0));
        RemoveSelected = Add(new(() => RemoveFromList(Selection), () => Selection.Count > 0));
        LocateAllMissing = Add(new(() => _ = LocateAsync(Scope.Where(i => i.IsMissingFile).ToList()), () => _scopeMissingFiles > 0 && Operation is null));
        LocateSelected = Add(new(() => _ = LocateAsync(Selection.Where(i => i.IsMissingFile).ToList()), () => HasMissing && Operation is null));
        Import = new(() => _ = ImportAsync());
        ExportCsv = Add(new(() => _ = ExportAsync(Scope.ToList(), csv: true), () => View.Count > 0));
        ExportText = Add(new(() => _ = ExportAsync(Scope.ToList(), csv: false), () => View.Count > 0));
        ExportSelectedCsv = Add(new(() => _ = ExportAsync(Selection, csv: true), () => Selection.Count > 0));
        ExportSelectedText = Add(new(() => _ = ExportAsync(Selection, csv: false), () => Selection.Count > 0));
        ClearDestinations = new(() => { RecentDestinations.Clear(); Settings.Destinations = []; Settings.Save(); Raise(nameof(HasDestinations)); });
        ResetPreferences = new(ResetAll);
    }

    private void UpdateScope()
    {
        int files = 0, missing = 0, missingFiles = 0, available = 0, failed = 0;
        foreach (var i in Scope)
        {
            if (i.Entry.IsFileSystem && i.Status == Availability.Found) files++;
            if (i.Status == Availability.Missing) missing++;
            if (i.IsMissingFile) missingFiles++; // a web address can be missing too, but can't be searched for
            if (IsAvailable(i)) available++; else if (IsFailed(i)) failed++;
        }
        (_scopeFiles, _scopeMissing, _scopeMissingFiles, _scopeAvailable, _scopeFailed) = (files, missing, missingFiles, available, failed);
        foreach (var name in new[] { nameof(SelectAvailableText), nameof(SelectMissingText), nameof(CopyFoundFilesText), nameof(CopyFoundPathsText),
            nameof(CopyMissingPathsText), nameof(RecheckFailedText), nameof(RemoveMissingText), nameof(LocateMissingText), nameof(ScopeNote) }) Raise(name);
    }

    // ---------- Import and export ----------

    private async Task ImportAsync()
    {
        if (PickTextFile() is not { } path) return;
        try
        {
            var text = await ListFiles.ReadAsync(path);
            if (string.IsNullOrWhiteSpace(text)) { Notify(NoticeKind.Info, "That file is empty."); return; }
            if (Path.GetExtension(path).ToLowerInvariant() is not (".csv" or ".tsv")) { await AddLines([text.Trim()], alwaysCheck: true); return; }

            // Only the paths are taken over. Exported statuses, sizes and dates may be outdated, so everything is checked again.
            var table = await Task.Run(() => CsvTable.Parse(text));
            var column = table.PathColumn;
            if (column is null && table.Columns.Count > 0)
            {
                var dialog = new ColumnDialog(table);
                column = await ShowAsync(dialog, dialog.Answer);
                if (column is null) return;
            }
            var (values, empty) = column is { } c ? table.Values(c) : ([], 0);
            if (values.Count == 0) { Notify(NoticeKind.Info, "No paths were found in that file."); return; }
            Notification = null;
            await AddLines(values, alwaysCheck: true);
            if (Notification is null) // otherwise relative paths need a base folder, which matters more
                Notify(NoticeKind.Success, $"Imported {Count(values.Count, "row", "rows")} from {Path.GetFileName(path)}{(empty > 0 ? $"  ·  {Count(empty, "row", "rows")} without a path skipped" : "")}. Checking them again.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify(NoticeKind.Error, "Couldn’t import that file.", [e.Message]); }
    }

    private async Task ExportAsync(IReadOnlyList<ResultItem> items, bool csv)
    {
        items = items.ToList();
        var sensitive = items.Count(i => ListFiles.HasPrivateParts(i.Entry));
        var includePrivate = false;
        if (sensitive > 0)
        {
            var answer = await AskAsync(new ConfirmDialog
            {
                Title = "Leave out private parts of links?",
                Message = $"{Count(sensitive, "link contains", "links contain")} sign-in details or parameters after “?”. These can act like a password to anyone who reads the file. Without them, some links may not open.",
                ConfirmText = "Leave them out",
                AlternateText = "Include everything",
            });
            if (answer == DialogAnswer.Cancel) return;
            includePrivate = answer == DialogAnswer.Alternate;
        }
        if (PickSaveFile($"Export {Count(items.Count, "entry", "entries")}", csv ? "csv" : "txt") is not { } path) return;
        try
        {
            var content = await Task.Run(() => csv
                ? ListFiles.ToCsv(items.Select(i => new ExportRow(i.Name, TypeOf(i), i.StatusText, i.Entry, i.Result.Size, i.Result.Modified, i.Result.Detail)), includePrivate)
                : ListFiles.ToText(items.Select(i => i.Entry), includePrivate));
            await ListFiles.SaveAsync(path, content);
            Notify(NoticeKind.Success, $"Exported {Count(items.Count, "entry", "entries")} to {Path.GetFileName(path)}{(sensitive > 0 && !includePrivate ? $"  ·  private parts of {Count(sensitive, "link", "links")} left out" : "")}", null, "Show file", () => _ = Core.Operations.ShellLauncher.RevealAsync([path]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify(NoticeKind.Error, "Couldn’t save the export.", [e.Message]); }
    }

    private static string TypeOf(ResultItem i) => i.IsUrl ? "Link" : i.IsFolder ? "Folder" : i.Status == Availability.Found ? "File" : i.Entry.IsFileSystem ? "Path" : "";

    // ---------- Preferences ----------

    private string? _shortcutProblem;
    private void Store([System.Runtime.CompilerServices.CallerMemberName] string? name = null) { Settings.Save(); Raise(name); }

    private void InitialisePreferences()
    {
        if (Settings.RememberDestinations) foreach (var path in Settings.Destinations.Take(MaxRecentDestinations)) RecentDestinations.Add(path);
    }

    public ObservableCollection<string> RecentDestinations { get; } = [];
    public bool HasDestinations => RecentDestinations.Count > 0;

    internal void RememberDestination(string path)
    {
        for (var i = RecentDestinations.Count - 1; i >= 0; i--) if (Core.Operations.PathRelations.AreEqual(RecentDestinations[i], path)) RecentDestinations.RemoveAt(i);
        RecentDestinations.Insert(0, path);
        while (RecentDestinations.Count > MaxRecentDestinations) RecentDestinations.RemoveAt(MaxRecentDestinations);
        Raise(nameof(HasDestinations));
        if (Settings.RememberDestinations) { Settings.Destinations = [.. RecentDestinations]; Settings.Save(); }
    }

    public AppTheme Theme
    {
        get => Settings.Theme;
        set { if (Settings.Theme == value) return; Settings.Theme = value; ThemeService.Apply(value); Store(); }
    }

    public bool CheckAfterPaste { get => Settings.CheckAfterPaste; set { Settings.CheckAfterPaste = value; Store(); } }
    public bool CollapseAfterCheck { get => Settings.CollapseInput; set { Settings.CollapseInput = value; Store(); } }
    public bool ShowLocation { get => Settings.ShowLocation; set { Settings.ShowLocation = value; Store(); } }
    public bool ShowSize { get => Settings.ShowSize; set { Settings.ShowSize = value; Store(); } }
    public bool ShowModified { get => Settings.ShowModified; set { Settings.ShowModified = value; Store(); } }

    public bool RememberDestinations
    {
        get => Settings.RememberDestinations;
        set { Settings.RememberDestinations = value; Settings.Destinations = value ? [.. RecentDestinations] : []; Store(); }
    }

    public string Shortcut => Settings.Shortcut;
    public string? ShortcutProblem { get => _shortcutProblem; private set => Set(ref _shortcutProblem, value); }

    public bool ShortcutEnabled
    {
        get => Settings.ShortcutEnabled;
        set
        {
            Settings.ShortcutEnabled = value && TryShortcut(Settings.Shortcut);
            if (!value) { ApplyShortcut(null); ShortcutProblem = null; }
            Store();
        }
    }

    /// <summary>Called at startup. Keeps the preference if another app has the keys right now.</summary>
    public void RestoreShortcut()
    {
        if (Settings.ShortcutEnabled && !TryShortcut(Settings.Shortcut)) Notify(NoticeKind.Info, $"The shortcut {Settings.Shortcut} is in use by another app.");
    }

    /// <summary>Records a new shortcut typed by the user. The old one stays if the new one can't be used.</summary>
    public void SetShortcut(ModifierKeys modifiers, Key key)
    {
        if (!GlobalShortcut.IsAllowed(modifiers, key)) { ShortcutProblem = "Use Ctrl, Alt or Win with a letter, number or function key."; return; }
        var text = GlobalShortcut.Format(modifiers, key);
        if (Settings.ShortcutEnabled && !TryShortcut(text))
        {
            var problem = ShortcutProblem;
            ApplyShortcut(Settings.Shortcut);
            ShortcutProblem = problem;
            return;
        }
        ShortcutProblem = null;
        Settings.Shortcut = text;
        Store(nameof(Shortcut));
    }

    private bool TryShortcut(string text)
    {
        var ok = ApplyShortcut(text);
        ShortcutProblem = ok ? null : $"{text} is already used by another app. Choose another.";
        return ok;
    }

    private void ResetAll()
    {
        var defaults = new Settings();
        ApplyShortcut(null);
        (Settings.CheckAfterPaste, Settings.CollapseInput, Settings.RememberDestinations, Settings.Destinations) = (defaults.CheckAfterPaste, defaults.CollapseInput, false, []);
        (Settings.ShortcutEnabled, Settings.Shortcut, Settings.Theme) = (false, defaults.Shortcut, defaults.Theme);
        (Settings.ShowLocation, Settings.ShowSize, Settings.ShowModified, Settings.ColumnWidths) = (true, true, true, []);
        ShortcutProblem = null;
        ThemeService.Apply(Settings.Theme);
        Settings.Save();
        Raise(null);
        Notify(NoticeKind.Success, "Preferences reset.");
    }
}
