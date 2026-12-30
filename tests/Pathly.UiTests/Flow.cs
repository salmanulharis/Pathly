using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Pathly.Controls;
using Pathly.Core.Checking;
using Pathly.Core.Operations;
using Pathly.Services;
using Pathly.Tests;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>End-to-end checks; more are in Tools.cs. Every one starts from a fresh window and a fresh disposable folder.</summary>
internal static partial class Flow
{
    private const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift;

    /// <param name="only">Part of a test's name.</param>
    public static async Task<int> RunAsync(string? only)
    {
        if (!PrivateDesktop.IsPrivate) throw new InvalidOperationException("Refusing to run: this would use the user's own clipboard.");
        int passed = 0, failed = 0;
        foreach (var method in typeof(Flow).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(Task) && m.GetParameters() is [{ } a, { } b] && a.ParameterType == typeof(Harness) && b.ParameterType == typeof(TempFolder)))
        {
            if (only is not null && !method.Name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
            using var t = new TempFolder();
            Clipboard.Clear(); // the private one
            var h = new Harness();
            await Harness.Idle();
            string? problem = null;
            try { await (Task)method.Invoke(null, [h, t])!; }
            catch (Exception e)
            {
                e = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
                problem = e.Message.ReplaceLineEndings(" ") + e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Flow.cs"))?.Trim();
            }
            Console.WriteLine($"{(problem is null ? "PASS" : "FAIL")}  {method.Name.Replace('_', ' ')}{(problem is null ? "" : "\n      " + problem)}");
            if (problem is null) passed++; else failed++;
            h.Model.Dialog?.Dismiss();
            h.Window.Close();
            await Harness.Idle();
        }
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed;
    }

    private static async Task Load(Harness h, params string[] lines)
    {
        await h.Model.AddLines(lines);
        await h.Checked();
    }

    private static string[] ClipboardFiles() => Clipboard.GetFileDropList().Cast<string>().ToArray();
    // Read through another implementation than the one under test.
    private static bool ClipboardIsCut() => Clipboard.GetData("Preferred DropEffect") is MemoryStream s && s.ReadByte() == 2;

    // ---------- Input ----------

    private static async Task Typing_checks_collapses_and_moves_focus_to_the_results(Harness h, TempFolder t)
    {
        var box = h.Get<TextBox>("InputBox");
        Assert.True(box.IsKeyboardFocused, "The input should be ready for typing.");
        Assert.True(h.Get<TextBlock>("EmptyHeading").IsVisible);
        await h.Type(t.File("one.txt"));
        await h.Press(Key.Enter, Shift);
        await h.Type(t.At("gone.txt"));
        Assert.Equal(2, box.LineCount);
        await h.Press(Key.Enter);
        await h.Checked();
        Assert.Equal(["Found", "Missing"], h.Model.Items.Select(i => i.StatusText));
        Assert.True(h.Model.IsInputCollapsed && h.Get<Border>("InputBar").IsVisible && !box.IsVisible);
        Assert.True(h.Get<ResultsList>("Results").IsKeyboardFocusWithin, "Focus should move to the results.");
        Assert.Contains("2 paths", h.Get<TextBlock>("BarHint").Text);
    }

    private static async Task Collapsed_input_expands_with_everything_and_edits_are_applied(Harness h, TempFolder t)
    {
        string a = t.File("a.txt"), b = t.File("b.txt");
        await Load(h, a, b);
        var kept = h.Item("b.txt");
        await h.Press(Key.L, Ctrl);
        var box = h.Get<TextBox>("InputBox");
        Assert.True(box.IsVisible && box.IsKeyboardFocused);
        Assert.Equal(a + "\r\n" + b, box.Text);
        await h.Press(Key.Z, Ctrl);
        Assert.Equal(a + "\r\n" + b, box.Text); // undo can't step back to the emptied box
        box.Text = b + "\r\n" + t.At("new.txt");
        await h.Press(Key.Enter);
        await h.Checked();
        Assert.Equal(["b.txt", "new.txt"], h.Model.Items.Select(i => i.Name));
        Assert.Same(kept, h.Model.Items[0]);
        Assert.True(h.Model.IsInputCollapsed);
        await h.Press(Key.L, Ctrl);
        await h.Press(Key.Escape);
        Assert.True(h.Model.IsInputCollapsed && h.Model.InputText.StartsWith(b));
    }

    private static async Task Pasting_paths_adds_entries_and_never_moves_files(Harness h, TempFolder t)
    {
        string a = t.File("a.txt"), b = t.File("b.txt"), c = t.File("c.txt");
        Clipboard.SetText(a + "\r\n\"" + b + "\"\r\n" + a);
        await h.Press(Key.V, Ctrl); // focus is in the empty input
        await h.Checked();
        Assert.Equal(["a.txt", "b.txt"], h.Model.Items.Select(i => i.Name));
        Assert.Contains("1 duplicate skipped", h.Model.InputHint);

        Clipboard.SetFileDropList([c]);
        await h.Press(Key.V, Ctrl); // focus is in the results
        await h.Checked();
        Assert.Equal(["a.txt", "b.txt", "c.txt"], h.Model.Items.Select(i => i.Name));
        Assert.True(File.Exists(a) && File.Exists(b) && File.Exists(c) && h.Model.Operation is null);
        Assert.Equal([c], ClipboardFiles());

        Clipboard.SetText(t.At("d.txt"));
        h.Get<TextBox>("QuickAdd").Focus();
        await h.Press(Key.V, Ctrl);
        await h.Checked();
        await h.Type(t.At("e.txt"));
        await h.Press(Key.Enter);
        await h.Checked();
        Assert.Equal(5, h.Model.Items.Count);
        Assert.Equal("", h.Get<TextBox>("QuickAdd").Text);
        Assert.Equal(6, h.Model.InputText.Split('\n').Length); // the duplicate the user pasted is still in their text
    }

    private static async Task Automatic_checking_and_collapsing_can_be_turned_off(Harness h, TempFolder t)
    {
        h.Model.CheckAfterPaste = h.Model.CollapseAfterCheck = false;
        Clipboard.SetText(t.File("a.txt") + "\r\n" + t.File("b.txt"));
        await h.Press(Key.V, Ctrl);
        Assert.Empty(h.Model.Items);
        Assert.Equal(2, h.Get<TextBox>("InputBox").LineCount);
        await h.Press(Key.Enter);
        await h.Checked();
        Assert.True(h.Model.Items.Count == 2 && h.Model.IsEditorVisible);
        h.Model.CheckAfterPaste = true;
        Clipboard.SetText(t.File("c.txt"));
        await h.Press(Key.V, Ctrl);
        await h.Checked();
        Assert.Equal(3, h.Model.Items.Count);
        Assert.Contains("c.txt", h.Get<TextBox>("InputBox").Text);
    }

    private static async Task Overlapping_pastes_rechecks_and_clears_keep_order_and_drop_stale_results(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 60).Select(i => t.File($"{i:00}.txt")).ToArray();
        foreach (var batch in files.Chunk(3))
        {
            _ = h.Model.AddLines(batch);
            if (batch[0].EndsWith("30.txt")) { h.Model.StopChecking(); h.Model.RecheckAll.Execute(null); }
        }
        await h.Checked();
        Assert.Equal(files, h.Model.Items.Select(i => i.FullText));
        h.Model.RecheckAll.Execute(null);
        await h.Checked();
        Assert.All(h.Model.Items, i => Assert.Equal(Availability.Found, i.Status));

        _ = h.Model.AddLines([t.File("late.txt")]);
        h.Model.Clear.Execute(null);
        await Task.Delay(150);
        Assert.True(h.Model.Items.Count == 0 && h.Model.InputText.Length == 0 && !h.Model.IsChecking);
        Assert.True(h.Get<TextBox>("InputBox").IsVisible);

        // Removing while a submission is being read must not bring the removed entries back.
        await Load(h, files[..6]);
        h.Select(h.Item("00.txt"));
        _ = h.Model.AddLines([files[10]]);
        h.Model.RemoveSelected.Execute(null);
        await h.Checked();
        Assert.Equal(files[1..6].Append(files[10]), h.Model.Items.Select(i => i.FullText));
    }

    private static async Task Dropping_files_adds_them_and_never_answers_move(Harness h, TempFolder t)
    {
        string[] files = [t.File("a.txt"), t.Folder("dir")];
        Assert.Equal(OleDrop.Copy, OleDrop.Drop(h.Window, files, OleDrop.Copy | OleDrop.Move | OleDrop.Link));
        await Harness.Until(() => h.Model.Items.Count == 2, "the dropped files");
        await h.Checked();
        Assert.Equal(["Found", "Folder"], h.Model.Items.Select(i => i.StatusText));
        Assert.Equal(0, OleDrop.Drop(h.Window, files, OleDrop.Move));
    }

    // ---------- Selection ----------

    private static async Task Selection_follows_the_filter_and_quick_actions_use_what_is_shown(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.log"), t.At("gone1.txt"), t.At("gone2.log"), t.Folder("dir"));
        var list = h.Get<ResultsList>("Results");
        list.SelectAll();
        await Harness.Idle();
        Assert.Equal(5, h.Model.Selection.Count);
        h.Model.Filters.Single(f => f.Label == "Missing").Select.Execute(null);
        await Harness.Idle();
        Assert.Equal(2, h.Model.Selection.Count); // hidden rows are no longer selected
        Assert.Equal(list.SelectedItems.Cast<ResultItem>().ToHashSet(), h.Model.Selection.ToHashSet());
        h.Model.ClearFilters.Execute(null);

        h.Get<TextBox>("SearchBox").Text = ".log";
        await Harness.Until(() => h.Model.View.Count == 2, "the search");
        Assert.Contains("(1)", h.Model.CopyFoundFilesText);
        h.Model.SelectAvailable.Execute(null);
        await Harness.Idle();
        Assert.Equal(["b.log"], h.Model.Selection.Select(i => i.Name));
        h.Model.InvertSelection.Execute(null);
        await Harness.Idle();
        Assert.Equal(["gone2.log"], h.Model.Selection.Select(i => i.Name));
        h.Model.CopyMissingPaths.Execute(null);
        Assert.Equal(t.At("gone2.log"), Clipboard.GetText());
        h.Model.CopyFoundFiles.Execute(null);
        Assert.Equal([t.At("b.log")], ClipboardFiles());
        h.Model.RemoveMissing.Execute(null);
        await Harness.Idle();
        Assert.Equal(4, h.Model.Items.Count);
        Assert.DoesNotContain("gone2.log", h.Model.InputText);
        h.Model.ClearFilters.Execute(null);
        await Harness.Idle();
        Assert.Equal(["a.txt", "b.log", "gone1.txt", "dir"], h.Model.View.Cast<ResultItem>().Select(i => i.Name));
    }

    private static async Task Assistive_technology_can_extend_the_selection_after_a_menu_was_used(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"), t.File("c.txt"));
        var list = h.Get<ResultsList>("Results");
        ISelectionItemProvider Row(int i) => (ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(list).GetChildren()
            .Where(p => p.GetPattern(PatternInterface.SelectionItem) is not null).ElementAt(i).GetPattern(PatternInterface.SelectionItem);
        Row(0).Select();
        await Harness.Idle();
        var menu = list.ContextMenu!;
        menu.PlacementTarget = list;
        menu.IsOpen = true;
        await Harness.Until(() => menu.IsVisible, "the context menu");
        menu.IsOpen = false;
        await Harness.Idle();
        Row(1).AddToSelection();
        await Harness.Idle();
        Assert.Equal(["a.txt", "b.txt"], h.Model.Selection.Select(i => i.Name).Order());
        // Again, with the keyboard focus inside a row, as it is after a right-click.
        ((ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(1)).Focus();
        await h.Choose("MoreButton", "Copy names");
        Row(2).AddToSelection();
        await Harness.Idle();
        Assert.Equal(3, h.Model.Selection.Count);
        Row(0).RemoveFromSelection();
        await Harness.Idle();
        Assert.Equal(["b.txt", "c.txt"], h.Model.Selection.Select(i => i.Name).Order());
        Assert.Equal(h.Model.Selection.ToHashSet(), list.SelectedItems.Cast<ResultItem>().ToHashSet());

        // The arrow keys still select, extend and move as usual.
        Row(0).Select();
        ((ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0)).Focus();
        await h.Press(Key.Down);
        Assert.Equal(["b.txt"], h.Model.Selection.Select(i => i.Name));
        await h.Press(Key.Down, Shift);
        Assert.Equal(["b.txt", "c.txt"], h.Model.Selection.Select(i => i.Name).Order());
        await h.Press(Key.A, Ctrl);
        Assert.Equal(3, h.Model.Selection.Count);
    }

    private static async Task Mixed_selections_say_how_many_items_each_action_covers(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        await Load(h, t.File("a.txt"), t.File("b.txt"), t.At("gone.txt"), server.Base + "/ok.txt");
        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        Assert.Equal(("Copy 2", "Move 2 to…", "Delete 2", "Download 1…"), (h.Model.CopyLabel, h.Model.MoveToLabel, h.Model.DeleteLabel, h.Model.DownloadLabel));
        h.Select(h.Item("a.txt"), h.Item("b.txt"));
        await Harness.Idle();
        Assert.Equal("Copy", h.Get<ActionButton>("CopyButton").Label);
        Assert.False(h.Get<ActionButton>("DownloadButton").IsVisible);
        h.Select(h.Item("gone.txt"));
        await Harness.Idle();
        Assert.True(h.Get<ActionButton>("LocateButton").IsVisible && h.Get<ActionButton>("RemoveButton").IsVisible && !h.Get<ActionButton>("DeleteButton").IsVisible);

        h.Select(h.Item("ok.txt"));
        await Harness.Idle();
        await h.Click("DownloadButton");
        await h.GoTo(t.Folder("dest"));
        await h.OperationDone();
        Assert.Equal("hello pathly", File.ReadAllText(t.At("dest", "ok.txt")));
        Assert.Equal([t.At("dest", "ok.txt")], h.Model.Selection.Select(i => i.FullText));
        Assert.EndsWith(t.At("dest", "ok.txt"), h.Model.InputText);
    }

    // ---------- Clipboard and Explorer ----------

    private static async Task Cut_marks_follow_the_clipboard(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"), t.File(@"dir\c.txt"), t.At("dir"));
        h.Select(h.Item("a.txt"), h.Item("dir"));
        await h.Press(Key.X, Ctrl);
        Assert.Equal(["a.txt", "c.txt", "dir"], h.Model.Items.Where(i => i.IsCut).Select(i => i.Name));
        Assert.True(ClipboardIsCut());
        Clipboard.SetText("something else");
        await Harness.Until(() => !h.Model.Items.Any(i => i.IsCut), "the marks to clear");
        Assert.Equal("something else", Clipboard.GetText());
        await h.Checked();
        h.Select(h.Item("b.txt"));
        await h.Press(Key.C, Ctrl);
        Assert.False(ClipboardIsCut() || h.Item("b.txt").IsCut);
        await h.Press(Key.C, Ctrl | Shift);
        Assert.Equal(t.At("b.txt"), Clipboard.GetText());
    }

    private static async Task A_partly_failed_cut_and_paste_can_be_retried(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("locked.txt"), t.File("skipped.txt"), t.File("z.txt"));
        t.File(@"dest\skipped.txt", "already here");
        h.Get<ResultsList>("Results").SelectAll();
        await h.Press(Key.X, Ctrl);
        using (new FileStream(t.At("locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            h.Model.PasteFiles.Execute(null);
            await h.GoTo(t.At("dest"));
            await h.DialogOpen();
            await h.Click("ConflictSkip");
            await h.OperationDone();
        }
        Assert.Equal([t.At("locked.txt"), t.At("skipped.txt")], ClipboardFiles());
        Assert.True(ClipboardIsCut());
        Assert.Equal(["locked.txt", "skipped.txt"], h.Model.Items.Where(i => i.IsCut).Select(i => i.Name));
        Assert.Equal(NoticeKind.Partial, h.Model.Notification!.Kind);
        Assert.Contains(h.Model.Notification.Details, d => d.Contains("paste again"));
        await h.Click("NoticeActionButton");
        Assert.Equal(["locked.txt"], h.Model.Selection.Select(i => i.Name));
        Assert.Equal(t.At("dest", "a.txt"), h.Item("a.txt").FullText); // the list follows what moved
        Assert.Contains(t.At("dest", "a.txt"), h.Model.InputText);

        h.Model.PasteFiles.Execute(null);
        await h.GoTo(t.At("dest"));
        await h.DialogOpen();
        await h.Click("ConflictKeepBoth");
        await h.OperationDone();
        Assert.False(Clipboard.ContainsFileDropList()); // all moved: the cut is used up
        Assert.Equal(5, Directory.GetFiles(t.At("dest")).Length);
        Assert.DoesNotContain(h.Model.Items, i => i.IsCut);
        Assert.Equal("already here", File.ReadAllText(t.At("dest", "skipped.txt")));
    }

    private static async Task A_clipboard_changed_during_a_paste_is_left_alone(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"));
        t.File(@"dest\a.txt");
        h.Get<ResultsList>("Results").SelectAll();
        await h.Press(Key.X, Ctrl);
        h.Model.PasteFiles.Execute(null);
        await h.GoTo(t.At("dest"));
        await h.DialogOpen();
        Clipboard.SetText("copied meanwhile");
        await h.Click("ConflictKeepBoth");
        await h.OperationDone();
        Assert.Equal("copied meanwhile", Clipboard.GetText());
        Assert.Equal(3, Directory.GetFiles(t.At("dest")).Length);
        Assert.DoesNotContain(h.Model.Items, i => i.IsCut);
    }

    private static async Task A_cancelled_paste_keeps_the_cut(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"));
        t.File(@"dest\a.txt");
        h.Get<ResultsList>("Results").SelectAll();
        await h.Press(Key.X, Ctrl);
        h.Model.PasteFiles.Execute(null);
        await h.GoTo(t.At("dest"));
        await h.DialogOpen();
        await h.Press(Key.Escape);
        await h.OperationDone();
        Assert.Equal(2, ClipboardFiles().Length);
        Assert.Equal(2, h.Model.Items.Count(i => i.IsCut));
        Assert.True(File.Exists(t.At("a.txt")) && File.Exists(t.At("b.txt")));
    }

    private static async Task The_shell_can_paste_what_pathly_cut_and_the_list_notices(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"));
        h.Select(h.Item("a.txt"));
        await h.Press(Key.X, Ctrl);
        t.Folder("dest");
        ShellVerb(t.At("dest"), "paste"); // what Explorer runs for Ctrl+V in a folder
        await Harness.Until(() => File.Exists(t.At("dest", "a.txt")) && !File.Exists(t.At("a.txt")), "the Shell to move the file");
        h.Model.RefreshCutItems(); // the window does this when it regains the focus
        await Harness.Until(() => h.Item("a.txt").Status == Availability.Missing, "the list to notice");

        ShellVerb(t.At("dest", "a.txt"), "cut");
        Assert.True(ClipboardIsCut());
        await Load(h, t.Folder("back"));
        h.Select(h.Item("back"));
        await Harness.Idle();
        await h.Choose("MoreButton", "Paste files into “back”");
        await h.OperationDone();
        Assert.True(File.Exists(t.At("back", "a.txt")) && !File.Exists(t.At("dest", "a.txt")));
        Assert.False(ClipboardService.HasFiles);

        ShellVerb(t.At("b.txt"), "copy");
        h.Model.PasteIntoFolder.Execute(null);
        await h.OperationDone();
        Assert.True(File.Exists(t.At("back", "b.txt")) && File.Exists(t.At("b.txt")) && ClipboardService.HasFiles);
    }

    private static void ShellVerb(string path, string verb)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        shell.NameSpace(Path.GetDirectoryName(path)).ParseName(Path.GetFileName(path)).InvokeVerb(verb);
    }

    // ---------- Conflicts, deletion ----------

    private static async Task Merging_folders_asks_again_for_files_inside(Harness h, TempFolder t)
    {
        t.File(@"src\box\same.txt", "new"); t.File(@"src\box\extra.txt"); t.File(@"dest\box\same.txt", "old"); t.File(@"dest\box\mine.txt", "mine");
        await Load(h, t.At("src", "box"), t.At("src", "box", "same.txt"), t.At("src", "box", "extra.txt"));
        h.Select(h.Item("box"));
        await Harness.Idle();
        await h.Click("MoveToButton");
        await h.GoTo(t.At("dest"));
        await h.DialogOpen();
        Assert.Equal("Merge folders", ((Button)h.ById("ConflictReplace")).Content);
        Assert.True(h.ById("ConflictKeepBoth").IsKeyboardFocused, "Keep both should be the default.");
        var first = h.Model.Dialog;
        await h.Click("ConflictReplace");
        await Harness.Until(() => h.Model.Dialog is not null && h.Model.Dialog != first, "the question about the file");
        Assert.Equal("Replace", ((Button)h.ById("ConflictReplace")).Content);
        await h.Click("ConflictSkip");
        await h.OperationDone();
        Assert.Equal(("old", "mine"), (File.ReadAllText(t.At("dest", "box", "same.txt")), File.ReadAllText(t.At("dest", "box", "mine.txt"))));
        Assert.Equal(t.At("dest", "box", "extra.txt"), h.Item("extra.txt").FullText); // moved
        Assert.Equal(t.At("src", "box", "same.txt"), h.Item("same.txt").FullText); // left behind
        Assert.Equal(t.At("src", "box"), h.Item("box").FullText);
        Assert.Equal([t.At("dest")], h.Model.RecentDestinations);
    }

    private static async Task Deleting_focuses_cancel_and_goes_to_the_recycle_bin(Harness h, TempFolder t)
    {
        await Load(h, t.File("bin.txt", "recoverable"), t.File("keep.txt"));
        h.Select(h.Item("bin.txt"));
        await h.Press(Key.Delete);
        await h.DialogOpen();
        Assert.True(h.ById("DialogCancel").IsKeyboardFocused, "Cancel should have the focus.");
        await h.Press(Key.Enter);
        await Harness.Until(() => h.Model.Dialog is null, "the dialog to close");
        Assert.True(File.Exists(t.At("bin.txt")));

        await h.Click("DeleteButton");
        await h.DialogOpen();
        await h.Click("DialogConfirm");
        await h.OperationDone();
        try
        {
            Assert.False(File.Exists(t.At("bin.txt")));
            Assert.True(File.Exists(t.At("keep.txt")));
            Assert.Equal(Availability.Missing, h.Item("bin.txt").Status);
            Assert.Contains("Recycle Bin", h.Model.Notification!.Text);
        }
        finally
        {
            // Restored to this test's folder by its original location, which is unique to this run.
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace(10).Items())
                if (string.Equals((string)item.ExtendedProperty("System.Recycle.DeletedFrom"), t.Root, StringComparison.OrdinalIgnoreCase)) item.InvokeVerb("undelete");
            Assert.True(File.Exists(t.At("bin.txt")), "The test file was not restored.");
        }
    }

    private static async Task Removing_from_the_list_does_not_touch_files(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"));
        h.Select(h.Item("a.txt"));
        await Harness.Idle();
        await h.Choose("MoreButton", "Remove from list");
        Assert.Single(h.Model.Items);
        Assert.True(File.Exists(t.At("a.txt")));
        Assert.Equal(t.At("b.txt"), h.Model.InputText.Trim());
    }

    // ---------- Locate, export, import, settings ----------

    private static async Task Locating_lists_every_match_and_changes_only_what_is_chosen(Harness h, TempFolder t)
    {
        string m1 = t.File(@"archive\2024\report.pdf"), m2 = t.File(@"archive\2025\report.pdf"), n = t.File(@"archive\notes.txt");
        await Load(h, t.At("report.pdf"), t.At("notes.txt"), t.At("lost.txt"));
        Assert.Equal("Locate files…", h.Model.Notification?.ActionText); // everything is missing, so it is offered
        h.Model.PickFolders = _ => [t.At("archive")];
        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        await h.Click("LocateButton");
        await h.DialogOpen();
        var dialog = (LocateDialog)h.Model.Dialog!;
        await Harness.Until(() => dialog.IsIdle, "the search");
        var candidates = dialog.Rows.OfType<LocateCandidate>().ToList();
        Assert.Equal(new[] { m1, m2, n }.Order(), candidates.Select(c => c.Path).Order());
        Assert.DoesNotContain(candidates, c => c.IsChosen);
        Assert.False(h.ById("LocateApply").IsEnabled);
        dialog.CopyPath.Execute(candidates[0]);
        Assert.Equal(candidates[0].Path, Clipboard.GetText());

        var boxes = Harness.Descendants<CheckBox>(h.Get<ContentControl>("DialogHost")).ToDictionary(AutomationProperties.GetName);
        boxes[m1].IsChecked = true;
        boxes[m2].IsChecked = true; // only one can be right
        Assert.Equal([m2], candidates.Where(c => c.IsChosen).Select(c => c.Path));
        await h.Click("LocateApply");
        await h.Checked();
        Assert.Equal([(m2, "Found"), (t.At("notes.txt"), "Missing"), (t.At("lost.txt"), "Missing")], h.Model.Items.Select(i => (i.FullText, i.StatusText)));
        Assert.StartsWith(m2, h.Model.InputText);
        Assert.True(File.Exists(m1) && File.Exists(m2) && File.Exists(n));
    }

    private static async Task Export_warns_about_private_links_and_import_reads_it_back(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        await Load(h, t.File("ä.txt"), server.Base + "/ok.txt?token=secret");
        h.Model.PickSaveFile = (_, extension) => t.At("out." + extension);
        await h.Choose("ListMenuButton", "Export as CSV");
        await h.DialogOpen();
        await h.Press(Key.Escape);
        await Harness.Idle();
        Assert.False(File.Exists(t.At("out.csv")));
        await h.Choose("ListMenuButton", "Export as CSV");
        await h.DialogOpen();
        await h.Click("DialogConfirm");
        await Harness.Until(() => h.Model.Notification?.Kind == NoticeKind.Success, "the export");
        var csv = File.ReadAllText(t.At("out.csv"));
        Assert.Contains("ä.txt,File,Found,", csv);
        Assert.DoesNotContain("secret", csv);

        await h.Choose("ListMenuButton", "Export paths as text");
        await h.DialogOpen();
        await h.Click("DialogAlternate");
        await Harness.Until(() => File.Exists(t.At("out.txt")) && File.ReadAllText(t.At("out.txt")).Contains("secret"), "the text export");
        h.Model.Clear.Execute(null);
        h.Model.PickTextFile = () => t.At("out.txt");
        await h.Choose("BrowseButton", "Import a list");
        await Harness.Until(() => h.Model.Items.Count == 2, "the import");
        await h.Checked();
        Assert.Equal(["Found", "Online"], h.Model.Items.Select(i => i.StatusText));
    }

    private static async Task Settings_are_kept_without_any_paths_and_can_be_reset(Harness h, TempFolder t)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR")!, "settings.json");
        t.File("a.txt");
        await Load(h, t.At("a.txt"));
        h.Select(h.Item("a.txt"));
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.Folder("dest"));
        await h.OperationDone();
        h.Model.Theme = AppTheme.Dark;
        h.Model.ShowLocation = false;
        Assert.DoesNotContain("PathlyTests", File.ReadAllText(file)); // destinations are only for this session by default
        h.Model.RememberDestinations = true;
        Assert.Contains("dest", File.ReadAllText(file));
        Assert.DoesNotContain("a.txt", File.ReadAllText(file));
        Assert.Equal([t.At("dest")], new MainViewModel(Settings.Load()).RecentDestinations);
        h.Model.ClearDestinations.Execute(null);
        Assert.DoesNotContain("PathlyTests", File.ReadAllText(file));

        var columns = ((GridView)h.Get<ResultsList>("Results").View).Columns;
        Assert.DoesNotContain(columns, c => (c.Header as GridViewColumnHeader)?.Tag is SortColumn.Location);
        h.Model.ResetPreferences.Execute(null);
        await Harness.Idle();
        Assert.Contains(columns, c => (c.Header as GridViewColumnHeader)?.Tag is SortColumn.Location);
        Assert.Equal((AppTheme.System, true, false), (Settings.Load().Theme, h.Model.CheckAfterPaste, h.Model.ShortcutEnabled));
    }

    private static async Task The_global_shortcut_is_off_by_default_and_reports_conflicts(Harness h, TempFolder t)
    {
        Assert.False(h.Model.ShortcutEnabled);
        // Windows allows hotkeys only on the interactive desktop, so the registration itself is simulated here and tried for real by "shots".
        h.Model.ApplyShortcut = text => text != "Ctrl+Alt+P";
        h.Model.ShortcutEnabled = true;
        Assert.False(h.Model.ShortcutEnabled);
        Assert.Contains("already used", h.Model.ShortcutProblem);
        h.Model.SetShortcut(ModifierKeys.None, Key.A);
        Assert.Contains("Use Ctrl", h.Model.ShortcutProblem);
        h.Model.SetShortcut(Ctrl | Shift, Key.F9);
        h.Model.ShortcutEnabled = true;
        Assert.Equal((true, "Ctrl+Shift+F9", null), (h.Model.ShortcutEnabled, h.Model.Shortcut, h.Model.ShortcutProblem));
        await Harness.Idle();
    }

    // ---------- Layout and accessibility ----------

    private static async Task Every_size_keeps_controls_inside_the_window_and_named(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        await Load(h, [.. Enumerable.Range(0, 12).Select(i => t.File($"A fairly long document name number {i}.docx")), t.At("gone.txt"), server.Base + "/ok.txt"]);
        var list = h.Get<ResultsList>("Results");
        var problems = new List<string>();
        // At 175% on a 1080p screen the usable area is about 1097 by 617 device-independent pixels.
        foreach (var (width, height) in new[] { (560, 420), (640, 480), (760, 520), (900, 600), (1097, 617), (1080, 700), (1500, 900) })
            foreach (var selected in new[] { 0, 1, 14, -1 })
            {
                (h.Window.Width, h.Window.Height) = (width, height);
                list.UnselectAll();
                if (selected == -1) h.Select(h.Item("gone.txt")); else h.Select([.. h.Model.Items.Take(selected)]);
                await Harness.Idle();
                var bounds = new Rect(0, 0, h.Window.ActualWidth, h.Window.ActualHeight);
                var buttons = Harness.Descendants<ButtonBase>(h.Window).Where(b => b.IsVisible && b.ActualWidth > 0 && b is not (RepeatButton or GridViewColumnHeader)).ToList();
                var boxes = buttons.Select(b => (Button: b, Box: b.TransformToAncestor(h.Window).TransformBounds(new Rect(b.RenderSize)))).ToList();
                foreach (var (button, box) in boxes)
                {
                    var peer = UIElementAutomationPeer.CreatePeerForElement(button);
                    if (string.IsNullOrWhiteSpace(peer.GetName())) problems.Add($"{width}: {button.Name} has no name");
                    if (button is ActionButton { ShowLabel: false, ToolTip: null }) problems.Add($"{width}: {button.Name} has no tooltip");
                    if (button is CheckBox) continue; // rows can be scrolled partly out of view
                    if (!bounds.Contains(box)) problems.Add($"{width}/{selected}: {button.Name} is outside the window");
                    foreach (var (otherButton, otherBox) in boxes)
                        if (button is ActionButton && otherButton is ActionButton && button != otherButton && Rect.Intersect(box, otherBox) is { IsEmpty: false, Width: > 1, Height: > 1 }) problems.Add($"{width}/{selected}: {button.Name} overlaps {otherButton.Name}");
                }
                var columns = ((GridView)list.View).Columns;
                if (columns.Sum(c => c.ActualWidth) > list.ActualWidth) problems.Add($"{width}: columns are too wide");
                if (columns[1].ActualWidth < 200) problems.Add($"{width}: the name column is only {columns[1].ActualWidth:0}");
                if (list.ActualHeight < 100) problems.Add($"{width}x{height}: only {list.ActualHeight:0} left for results");
            }
        Assert.True(problems.Count == 0, string.Join("; ", problems.Distinct().Take(8)));
    }

    private static async Task Dialogs_fit_the_smallest_window(Harness h, TempFolder t)
    {
        (h.Window.Width, h.Window.Height) = (h.Window.MinWidth, h.Window.MinHeight);
        var name = "A rather long file name that needs more than one line in a dialog title.docx";
        for (var i = 0; i < 40; i++) t.File($@"found\{i}\gone.txt");
        await Load(h, [t.File(name), t.At("gone.txt"), .. Enumerable.Range(0, 30).Select(i => t.File($"{i}.txt"))]);
        t.File($@"dest\{name}"); t.File(@"dest\0.txt");
        async Task Check(string what)
        {
            await h.DialogOpen();
            await Harness.Idle();
            var frame = h.Get<Border>("DialogFrame");
            var inner = new Rect(frame.RenderSize);
            Assert.True(new Rect(0, 0, h.Window.ActualWidth, h.Window.ActualHeight).Contains(frame.TransformToAncestor(h.Window).TransformBounds(inner)), what + " is larger than the window");
            foreach (var b in Harness.Descendants<Button>(frame).Where(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(b).Length > 0))
                Assert.True(inner.Contains(b.TransformToAncestor(frame).TransformBounds(new Rect(b.RenderSize))), $"{what}: {b.Content} is cut off");
        }
        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        h.Model.Delete.Execute(null);
        await Check("Delete");
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        await Check("Conflict");
        h.Model.Dialog!.Dismiss();
        await h.OperationDone();
        h.Model.PickFolders = _ => [t.At("found")];
        h.Model.LocateAllMissing.Execute(null);
        await h.DialogOpen();
        var locate = (LocateDialog)h.Model.Dialog!;
        await Harness.Until(() => locate.IsIdle && locate.HasRows, "the search");
        locate.CopyPath.Execute(locate.Rows.OfType<LocateCandidate>().First());
        await Check("Locate");
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();

        for (var i = 0; i < 8; i++) h.Model.RememberDestination(t.At($"recent {i} with a rather long name so that it has to be shortened"));
        h.Model.CopyOrMoveTo(TransferKind.Copy, null);
        await h.DialogOpen();
        ((TextBox)h.ById("FolderPath")).Text = t.At("not there yet");
        await Harness.Until(() => ((FolderDialog)h.Model.Dialog!).IsMissing, "the folder check");
        await Check("Destination");
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();
        Clipboard.SetText(string.Join("\r\n", Enumerable.Range(0, 30).Select(i => $"see \"C:\\data\\file {i}.txt\"")));
        h.Model.ExtractPaths.Execute(null);
        await h.DialogOpen();
        await Harness.Until(() => ((ExtractDialog)h.Model.Dialog!).HasCandidates, "the extraction");
        await Check("Extract");
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();
        h.Select(h.Item(name));
        await Harness.Idle();
        h.Model.ShowDetails.Execute(null);
        await h.DialogOpen();
        await Harness.Until(() => ((DetailsDialog)h.Model.Dialog!).Rows.Any(r => r.Label == "Created"), "the details");
        await Check("Details");
        h.Model.Dialog!.Dismiss();
        await Harness.Idle();
        h.Model.PickTextFile = () => t.File("many.csv", string.Join(',', Enumerable.Range(0, 20).Select(i => "Col" + i)) + "\n" + string.Join(',', Enumerable.Range(0, 20)));
        h.Model.Import.Execute(null);
        await Check("Columns");
    }

    private static async Task Columns_keep_the_width_the_user_chose(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"));
        var list = h.Get<ResultsList>("Results");
        var header = Harness.Descendants<GridViewColumnHeader>(list).Single(c => c.Tag is SortColumn.Location);
        var grip = (Thumb)header.Template.FindName("PART_HeaderGripper", header);
        var before = header.Column!.ActualWidth;
        grip.RaiseEvent(new DragStartedEventArgs(0, 0));
        grip.RaiseEvent(new DragDeltaEventArgs(-60, 0));
        grip.RaiseEvent(new DragCompletedEventArgs(-60, 0, false));
        await Harness.Idle();
        Assert.Equal(before - 60, header.Column.ActualWidth, 2.0);
        Assert.Equal(before - 60, Settings.Load().ColumnWidths["Location"], 2.0);
        h.Window.Width = 1300;
        await Harness.Idle();
        Assert.Equal(before - 60, header.Column.ActualWidth, 2.0);
    }

    private static Task Long_names_keep_their_extension(Harness h, TempFolder t)
    {
        static bool Fits(string s) => s.Length <= 20;
        Assert.Equal("short.txt", MiddleEllipsisText.Shorten("short.txt", 0.4, Fits));
        var name = MiddleEllipsisText.Shorten("a very long quarterly report name final.xlsx", 0.4, Fits);
        Assert.True(name.Length == 20 && name.StartsWith("a very") && name.EndsWith(".xlsx") && name.Contains('…'), name);
        Assert.DoesNotContain('\uFFFD', new string(MiddleEllipsisText.Shorten(string.Concat(Enumerable.Repeat("😀", 40)), 0.4, Fits)).Normalize());
        return Task.CompletedTask;
    }
}
