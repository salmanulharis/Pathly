using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pathly.Controls;
using Pathly.Core.Checking;
using Pathly.Core.Operations;
using Pathly.Services;
using Pathly.Tests;
using Pathly.ViewModels;

namespace Pathly.UiTests;

/// <summary>Undo, base folder, destinations, extraction, details, import, dragging out and clipboard failures.</summary>
internal static partial class Flow
{
    private static string Text(Harness h, string id) => ((TextBlock)h.ById(id)).Text;

    // ---------- Clipboard failures ----------

    private static async Task Clipboard_failures_are_reported_and_never_leave_half_the_data(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"));
        h.Select(h.Item("a.txt"));
        Clipboard.SetText("precious");
        var (allocate, publish) = (ClipboardService.Allocate, ClipboardService.Publish);
        try
        {
            ClipboardService.Allocate = _ => IntPtr.Zero;
            await h.Press(Key.X, Ctrl);
            Assert.Contains("unchanged", h.Model.Notification!.Text);
            Assert.Equal("precious", Clipboard.GetText());
            Assert.False(h.Item("a.txt").IsCut);
            ClipboardService.Allocate = allocate;

            // Windows takes the "cut" marker but refuses the files.
            var calls = 0;
            ClipboardService.Publish = (format, memory) => ++calls == 2 ? IntPtr.Zero : publish(format, memory);
            await h.Press(Key.X, Ctrl);
            Assert.Equal(NoticeKind.Error, h.Model.Notification!.Kind);
            Assert.Contains("now empty", h.Model.Notification.Text);
            Assert.Empty(Clipboard.GetDataObject()!.GetFormats());
            Assert.False(h.Item("a.txt").IsCut);
        }
        finally { (ClipboardService.Allocate, ClipboardService.Publish) = (allocate, publish); }

        // Another program keeps the clipboard open: first for a moment, then for too long.
        Clipboard.SetText("precious");
        var holder = Hold(200);
        await h.Press(Key.C, Ctrl);
        await Harness.Until(() => h.Model.Notification?.Kind == NoticeKind.Success, "the copy to get through");
        await holder;
        Assert.Equal([t.At("a.txt")], ClipboardFiles());
        Clipboard.SetText("precious");
        holder = Hold(1500);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        h.Model.CopyFiles.Execute(null);
        Assert.True(clock.ElapsedMilliseconds < 200, "The window waited for the clipboard.");
        await Harness.Until(() => h.Model.Notification?.Kind == NoticeKind.Error, "the failure to be reported");
        await holder;
        Assert.Equal("precious", Clipboard.GetText());

        static async Task Hold(int milliseconds)
        {
            using var ready = new ManualResetEventSlim();
            var thread = Task.Run(() =>
            {
                Assert.True(OpenClipboard(IntPtr.Zero));
                ready.Set();
                Thread.Sleep(milliseconds);
                CloseClipboard();
            });
            ready.Wait();
            await thread;
        }
    }

    [DllImport("user32")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32")] private static extern bool CloseClipboard();

    // ---------- Dragging out ----------

    private static async Task Dragging_out_only_copies_what_exists_and_keeps_the_selection(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt", "A"), t.File("ü b.txt", "B"), t.At("gone.txt"), t.File(@"dir\in.txt"), t.At("dir"));
        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        t.Folder("dest");
        var effects = new List<(DragDropEffects Offered, int Answer)>();
        string[] paths = [];
        h.Window.StartDrag = (data, offered) =>
        {
            paths = (string[])data.GetData(DataFormats.FileDrop)!;
            Assert.True(h.Get<Border>("DragHint").Visibility == Visibility.Visible);
            Assert.Contains("copy 3 items", h.Get<TextBlock>("DragHintText").Text);
            // Even with Shift held, which means "move" everywhere else. Explorer's own drop target answers.
            effects.Add((offered, OleDrop.DropOnFolder(t.At("dest"), data, (int)offered, shift: true)));
            effects.Add((offered, OleDrop.DropOnFolder(t.At("dest"), data, (int)offered, shift: false)));
            // Dropping on Pathly itself does nothing.
            Assert.Equal(0, OleDrop.Drop(h.Window, paths, OleDrop.Copy));
            return DragDropEffects.Copy;
        };
        Assert.True(h.Window.DragOut());
        Assert.Equal([t.At("a.txt"), t.At("ü b.txt"), t.At("dir")], paths);
        Assert.All(effects, e => Assert.Equal(DragDropEffects.Copy, e.Offered));
        Assert.All(effects, e => Assert.True((e.Answer & OleDrop.Move) == 0, "The target was allowed to move."));
        await Harness.Until(() => File.Exists(t.At("dest", "dir", "in.txt")) && File.Exists(t.At("dest", "ü b.txt")), "the Shell to copy");
        Assert.True(File.Exists(t.At("a.txt")) && File.Exists(t.At("ü b.txt")) && File.Exists(t.At("dir", "in.txt")));
        Assert.Equal((5, 5), (h.Model.Items.Count, h.Model.Selection.Count));
        Assert.True(h.Get<Border>("DragHint").Visibility == Visibility.Collapsed);

        h.Select(h.Item("gone.txt"));
        await Harness.Idle();
        Assert.False(h.Window.DragOut());
    }

    private static async Task Pressing_a_selected_row_keeps_the_selection_until_released(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"), t.File("c.txt"));
        var list = h.Get<ResultsList>("Results");
        h.Select(h.Item("a.txt"), h.Item("b.txt"));
        await Harness.Idle();
        var row = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(h.Item("b.txt"));
        void Mouse(RoutedEvent what, UIElement on) => on.RaiseEvent(new MouseButtonEventArgs(InputManager.Current.PrimaryMouseDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = what });
        Mouse(UIElement.PreviewMouseDownEvent, row);
        await Harness.Idle();
        Assert.Equal(2, h.Model.Selection.Count); // may still become a drag
        Mouse(UIElement.PreviewMouseUpEvent, row);
        await Harness.Idle();
        Assert.Equal(["b.txt"], h.Model.Selection.Select(i => i.Name));

        h.Select(h.Item("a.txt"), h.Item("b.txt"));
        await Harness.Idle();
        var box = Harness.Descendants<CheckBox>(row).Single();
        Mouse(UIElement.PreviewMouseDownEvent, box);
        Mouse(UIElement.PreviewMouseUpEvent, box);
        await Harness.Idle();
        Assert.Equal(2, h.Model.Selection.Count); // a check box is not a drag handle, and isn't "the row" either
    }

    // ---------- Destinations ----------

    private static async Task A_destination_can_be_typed_and_is_created_only_on_request(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"), t.File("b.txt"));
        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        await h.Click("CopyToButton");
        await h.DialogOpen();
        var dialog = (FolderDialog)h.Model.Dialog!;
        var box = (TextBox)h.ById("FolderPath");
        Assert.Equal("Copy 2 items to", dialog.Title);
        Assert.True(box.IsKeyboardFocused, "The path should be ready for typing.");
        Assert.False(h.ById("FolderConfirm").IsEnabled);

        box.Text = "just a name";
        await Harness.Until(() => dialog.Message.Length > 0, "the explanation");
        Assert.Contains("full path", dialog.Message);
        box.Text = t.At("a.txt");
        await Harness.Until(() => dialog.Message.Contains("a file"), "the file to be refused");
        Assert.False(h.ById("FolderConfirm").IsEnabled);

        box.Text = $"\"{t.At("new", "deep")}\""; // as Explorer's "Copy as path" writes it
        await Harness.Until(() => dialog.IsMissing, "the missing folder");
        Assert.False(h.ById("FolderConfirm").IsEnabled);
        Assert.False(Directory.Exists(t.At("new")));
        ((CheckBox)h.ById("FolderCreate")).IsChecked = true;
        await Harness.Idle();
        Assert.Equal("Create folder and copy 2 items", dialog.ConfirmText);
        await h.Press(Key.Escape);
        Assert.True(h.Model.Dialog is null && !Directory.Exists(t.At("new")) && h.Model.Operation is null, "Cancelling must change nothing.");

        h.Get<ResultsList>("Results").SelectAll();
        await Harness.Idle();
        await h.Click("CopyToButton");
        await h.DialogOpen();
        ((TextBox)h.ById("FolderPath")).Text = t.At("new", "deep");
        await Harness.Until(() => ((FolderDialog)h.Model.Dialog!).IsMissing, "the missing folder");
        ((CheckBox)h.ById("FolderCreate")).IsChecked = true;
        await Harness.Idle();
        await h.Click("FolderConfirm");
        await Harness.Until(() => h.Model.Dialog is null && h.Model.Notification?.Kind == NoticeKind.Success, "the copy");
        await h.OperationDone();
        Assert.Equal(2, Directory.GetFiles(t.At("new", "deep")).Length);
        Assert.True(File.Exists(t.At("a.txt")));

        // The recent folder is offered, and Enter works straight after typing.
        await h.Click("MoveToButton");
        await h.DialogOpen();
        dialog = (FolderDialog)h.Model.Dialog!;
        Assert.Equal([t.At("new", "deep")], dialog.Recent);
        Assert.Equal("Move 2 items to", dialog.Title);
        ((TextBox)h.ById("FolderPath")).Text = t.Folder("other");
        await h.Press(Key.Enter);
        await Harness.Until(() => h.Model.Dialog is null, "Enter to confirm");
        await h.OperationDone();
        Assert.Equal(2, Directory.GetFiles(t.At("other")).Length);
        await h.OperationDone();

        // The clipboard changing while the dialog is open stops a move that no longer matches it.
        h.Get<ResultsList>("Results").SelectAll();
        await h.Press(Key.X, Ctrl);
        h.Model.PasteFiles.Execute(null);
        await h.DialogOpen();
        Assert.Equal("Move 2 items from the clipboard to", ((FolderDialog)h.Model.Dialog!).Title);
        Clipboard.SetText("something else");
        await h.GoTo(t.At("new"));
        await Harness.Idle();
        Assert.Contains("nothing was moved", h.Model.Notification!.Text);
        Assert.Equal(2, Directory.GetFiles(t.At("other")).Length);
    }

    private static async Task A_conflict_waits_for_a_dialog_that_is_open(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"));
        t.File(@"dest\a.txt", "old");
        h.Select(h.Item("a.txt"));
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        h.Model.ShowDetails.Execute(null); // opened while the copy was being prepared
        await Task.Delay(300);
        Assert.IsType<DetailsDialog>(h.Model.Dialog);
        h.Model.Dialog!.Dismiss();
        await Harness.Until(() => h.Model.Dialog is ConflictDialog, "the question");
        h.Model.Dialog!.Dismiss();
        await h.OperationDone();
        Assert.Equal("old", File.ReadAllText(t.At("dest", "a.txt")));
    }

    private static async Task Cancelling_takes_a_pending_question_away(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"));
        t.File(@"dest\a.txt", "old");
        h.Select(h.Item("a.txt"));
        await Harness.Idle();
        // While the question is showing.
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        await Harness.Until(() => h.Model.Dialog is ConflictDialog, "the question");
        h.Model.CancelOperation.Execute(null);
        await Harness.Until(() => h.Model.Operation is null && h.Model.Dialog is null, "the question to go away");
        // While it still waits behind another dialog: closing the window would otherwise hang on a question nobody asked for.
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        h.Model.ShowDetails.Execute(null);
        await Task.Delay(300);
        h.Model.CancelOperation.Execute(null);
        await Harness.Until(() => h.Model.Operation is null, "the operation to end");
        h.Model.Dialog!.Dismiss();
        await Task.Delay(150);
        Assert.True(h.Model.Dialog is null, "No question may appear after cancelling.");
        // Closing with the question open.
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        await Harness.Until(() => h.Model.Dialog is ConflictDialog, "the question");
        Assert.True(await h.Model.PrepareToCloseAsync().WaitAsync(TimeSpan.FromSeconds(5)), "Closing must be possible.");
        Assert.Equal("old", File.ReadAllText(t.At("dest", "a.txt")));
    }

    private static async Task Windows_may_not_end_Pathly_in_the_middle_of_a_file_operation(Harness h, TempFolder t)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        bool MayEnd()
        {
            var question = (SessionEndingCancelEventArgs)Activator.CreateInstance(typeof(SessionEndingCancelEventArgs), hidden, null, [ReasonSessionEnding.Shutdown], null)!;
            typeof(Application).GetMethod("OnSessionEnding", hidden)!.Invoke(Application.Current, [question]);
            return !question.Cancel;
        }
        await Load(h, t.File("a.txt"));
        t.File(@"dest\a.txt", "old");
        h.Select(h.Item("a.txt"));
        await Harness.Idle();
        Assert.True(MayEnd(), "Nothing is running.");
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        Assert.True(!MayEnd(), "A copy is being prepared.");
        await h.DialogOpen();
        h.Model.Dialog!.Dismiss();
        await h.OperationDone();
        Assert.True(MayEnd(), "It has ended.");
    }

    private static async Task A_copy_that_would_leave_something_out_asks_first(Harness h, TempFolder t)
    {
        t.File(@"box\a.txt"); t.File(@"real\b.txt"); t.Folder("dest");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{t.At("box", "link")}\" \"{t.At("real")}\"") { CreateNoWindow = true })!.WaitForExit();
        await Load(h, t.At("box"));
        h.Select(h.Item("box"));
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        await h.DialogOpen();
        var question = (ConfirmDialog)h.Model.Dialog!;
        Assert.Contains("1 link to another folder", question.Message);
        question.Dismiss();
        await h.OperationDone();
        Assert.True(!Directory.Exists(t.At("dest", "box")) && h.Model.Notification!.Text.Contains("Nothing was copied"), "Cancelling must copy nothing.");
        h.Model.CopyOrMoveTo(TransferKind.Copy, t.At("dest"));
        await h.DialogOpen();
        ((ConfirmDialog)h.Model.Dialog!).Confirm.Execute(null);
        await h.OperationDone();
        Assert.Equal(NoticeKind.Partial, h.Model.Notification!.Kind);
        Assert.Contains("1 incomplete", h.Model.Notification.Text);
        Assert.True(File.Exists(t.At("dest", "box", "a.txt")));
        Directory.Delete(t.At("box", "link"));
    }

    /// <summary>A share has no Recycle Bin, so this is refused before Windows is asked for anything.</summary>
    private static async Task A_deletion_that_cannot_be_undone_is_refused_and_explained(Harness h, TempFolder t)
    {
        var file = t.File("a.txt");
        var share = $@"\\localhost\{file[0]}${file[2..]}";
        if (!File.Exists(share)) { Console.WriteLine("      skipped: this account can't reach \\\\localhost\\C$"); return; }
        await Load(h, share);
        h.Select(h.Model.Items[0]);
        await Harness.Idle();
        h.Model.Delete.Execute(null);
        await h.DialogOpen();
        Assert.Contains("not deleted and stays where it is", ((ConfirmDialog)h.Model.Dialog!).Message);
        ((ConfirmDialog)h.Model.Dialog!).Confirm.Execute(null);
        await h.OperationDone();
        Assert.Equal("Nothing was moved to the Recycle Bin  ·  1 not deleted", h.Model.Notification!.Text);
        Assert.Contains("no Recycle Bin", h.Model.Notification.Details.Single());
        Assert.True(File.Exists(file), "The file must still be there.");
        Assert.Equal("Found", h.Model.Items[0].StatusText);
    }

    private static async Task Undo_finds_entries_that_moved_after_they_left_the_list(Harness h, TempFolder t)
    {
        await Load(h, t.File(@"box\a.txt"), t.File("b.txt"), t.At("box"));
        t.Folder("dest");
        h.Select(h.Item("a.txt"), h.Item("b.txt"));
        await Harness.Idle();
        h.Model.RemoveSelected.Execute(null);
        h.Select(h.Item("box"));
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Move, t.At("dest")); // takes a.txt along
        await h.OperationDone();
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Assert.Equal([t.At("dest", "box", "a.txt"), t.At("b.txt"), t.At("dest", "box")], h.Model.Items.Select(i => i.FullText));
        Assert.All(h.Model.Items, i => Assert.True(i.ExistsLocally, i.FullText));
        Assert.Contains(t.At("dest", "box", "a.txt"), h.Model.InputText);

        // Clearing the list while files are being moved.
        h.Select(h.Item("b.txt"));
        await Harness.Idle();
        h.Model.CopyOrMoveTo(TransferKind.Move, t.At("dest"));
        h.Model.Clear.Execute(null);
        await h.OperationDone();
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Assert.Equal(t.At("dest", "b.txt"), h.Item("b.txt").FullText);
        Assert.True(h.Item("b.txt").ExistsLocally, "It must be found where it was moved to.");
    }

    // ---------- Extraction ----------

    private static async Task Paths_are_extracted_from_text_only_after_confirmation(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        t.File("my report.txt");
        Clipboard.SetText($"Error in \"{t.At("my report.txt")}\", see {server.Base}/ok.txt.\r\nAlso {t.At("wrong.tx")} failed.\r\nAgain \"{t.At("my report.txt")}\".");
        await h.Choose("BrowseButton", "Extract paths");
        await h.DialogOpen();
        var dialog = (ExtractDialog)h.Model.Dialog!;
        await Harness.Until(() => dialog.HasCandidates, "the extraction");
        Assert.Equal([t.At("my report.txt"), server.Base + "/ok.txt", t.At("wrong.tx")], dialog.Candidates.Select(c => c.Text));
        Assert.True(h.Model.Items.Count == 0 && server.Requests.Count == 0, "Nothing may be checked before confirmation.");
        dialog.Candidates[1].IsChosen = false;
        dialog.Candidates[2].Text = "not a path";
        Assert.Equal("Add 1 path", dialog.ApplyText);
        dialog.Candidates[2].Text = t.At("right.txt");
        await Harness.Idle();
        await h.Click("ExtractApply");
        await Harness.Until(() => h.Model.Items.Count == 2, "the paths to be added");
        await h.Checked();
        Assert.Equal([("my report.txt", "Found"), ("right.txt", "Missing")], h.Model.Items.Select(i => (i.Name, i.StatusText)));
        Assert.Equal(0, server.Requests.Count);

        // Editing the text extracts again; Escape adds nothing.
        h.Model.ExtractPaths.Execute(null);
        await h.DialogOpen();
        dialog = (ExtractDialog)h.Model.Dialog!;
        ((TextBox)h.ById("ExtractText")).Text = "nothing here";
        await Harness.Until(() => dialog.Status.StartsWith("No full paths"), "the new result");
        await h.Press(Key.Escape);
        Assert.True(h.Model.Dialog is null && h.Model.Items.Count == 2);
    }

    // ---------- Relative paths ----------

    private static async Task Relative_paths_follow_the_base_folder(Harness h, TempFolder t)
    {
        t.File(@"one\src\app.js"); t.File(@"two\src\app.js"); t.File(@"two\only.txt"); t.File("outside.txt");
        await Load(h, @"src\app.js", @"..\outside.txt", "only.txt", t.At("outside.txt") + ".bak");
        Assert.Contains("base folder", h.Model.Notification!.Text);
        Assert.All(h.Model.Items.Take(2), i => Assert.Equal("Needs base folder", i.StatusLabel));
        await h.Click("NoticeActionButton");
        await h.GoTo(t.At("one"));
        await h.Checked();
        var app = h.Item("app.js");
        Assert.Equal((t.At("one", "src", "app.js"), "Found"), (app.FullText, app.StatusText)); // the resolved path is what is shown and used
        Assert.Equal(("Found", true), (h.Item("outside.txt").StatusText, h.Item("outside.txt").IsOutsideBase));
        Assert.Contains("outside base", h.Item("outside.txt").StatusLabel);
        Assert.True(h.ById("ChangeBase").IsVisible);
        Assert.StartsWith(@"src\app.js", h.Model.InputText); // what was entered is kept for editing

        // Another base looks everything relative up again and leaves the rest alone.
        var absolute = h.Item("outside.txt.bak");
        h.Model.SetBase(t.At("two"));
        await h.Checked();
        Assert.Equal(t.At("two", "src", "app.js"), h.Item("app.js").FullText);
        Assert.Equal("Found", h.Item("only.txt").StatusText);
        Assert.Same(absolute, h.Item("outside.txt.bak"));
        Assert.Equal(0, h.Model.UndoSteps);

        // Entries brought back follow the base folder in use now, like those that stayed, and nothing appears twice.
        h.Select(h.Item("app.js"));
        await Harness.Idle();
        h.Model.RemoveSelected.Execute(null);
        h.Model.SetBase(t.At("one"));
        await h.Checked();
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Assert.Equal((t.At("one", "src", "app.js"), "Found"), (h.Item("app.js").FullText, h.Item("app.js").StatusText));
        Assert.Equal(4, h.Model.Items.Count);
        h.Model.SetBase(t.At("two"));
        await h.Checked();
        Assert.Equal((4, "Found"), (h.Model.Items.Count, h.Item("only.txt").StatusText));

        // A moved entry stays in the list at its new place, whatever the base folder is.
        h.Select(h.Item("only.txt"));
        h.Model.CopyOrMoveTo(TransferKind.Move, t.Folder("dest"));
        await h.OperationDone();
        await h.Click("ClearBase");
        await h.Checked();
        Assert.Equal((t.At("dest", "only.txt"), "Found"), (h.Item("only.txt").FullText, h.Item("only.txt").StatusText));
        Assert.Equal("Invalid path", h.Model.Items[0].StatusText);
        h.Model.Settings.Save();
        Assert.DoesNotContain("PathlyTests", File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR")!, "settings.json"))); // for this session only
    }

    // ---------- Undo ----------

    private static async Task List_changes_can_be_undone_without_touching_files(Harness h, TempFolder t)
    {
        string a = t.File("a.txt"), b = t.File("b.txt"), gone = t.At("gone.txt");
        await Load(h, a, b, gone);
        var list = h.Get<ResultsList>("Results");
        void Expect(params string[] names)
        {
            Assert.Equal(names, h.Model.Items.Select(i => i.Name));
            Assert.Equal(names, h.Model.InputText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Path.GetFileName(l.Trim())));
        }

        h.Model.Clear.Execute(null);
        await Harness.Idle();
        Assert.Equal("Undo", h.Model.Notification!.ActionText);
        File.Delete(b); // changed while it was gone from the list
        await h.Press(Key.Z, Ctrl); // focus is in the empty input
        await h.Checked();
        Expect("a.txt", "b.txt", "gone.txt");
        Assert.Equal(["Found", "Missing", "Missing"], h.Model.Items.Select(i => i.StatusText)); // looked at again
        Assert.True(!File.Exists(b) && h.Model.IsInputCollapsed);

        // Two removals are undone in reverse, and what was added since stays.
        h.Model.RemoveMissing.Execute(null);
        h.Select(h.Item("a.txt"));
        await Harness.Idle();
        await h.Choose("MoreButton", "Remove from list");
        await Load(h, t.File("late.txt"));
        list.Focus();
        await h.Press(Key.Z, Ctrl);
        await h.Checked();
        Expect("a.txt", "late.txt");
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Expect("a.txt", "b.txt", "gone.txt", "late.txt");
        Assert.Equal(0, h.Model.UndoSteps);

        // Replacing the text by accident.
        await h.Press(Key.L, Ctrl);
        h.Get<TextBox>("InputBox").Text = t.At("new.txt");
        await h.Press(Key.Enter);
        await h.Checked();
        Expect("new.txt");
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Expect("a.txt", "b.txt", "gone.txt", "late.txt", "new.txt");

        // Undo after files were moved uses their present place, not the old one.
        h.Select(h.Item("late.txt"));
        await Harness.Idle();
        h.Model.RemoveMissing.Execute(null);
        h.Select(h.Item("late.txt"));
        h.Model.CopyOrMoveTo(TransferKind.Move, t.Folder("dest"));
        await h.OperationDone();
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Assert.Equal((t.At("dest", "late.txt"), "Found"), (h.Item("late.txt").FullText, h.Item("late.txt").StatusText));
        Assert.True(File.Exists(t.At("dest", "late.txt")) && !File.Exists(t.At("late.txt")), "Undo must not move files back.");
        Assert.Equal(5, h.Model.Items.Count);

        // A text box undoes its own typing first.
        var search = h.Get<TextBox>("SearchBox");
        h.Model.Clear.Execute(null);
        await Load(h, a);
        search.Focus();
        await h.Type("x");
        await h.Press(Key.Z, Ctrl);
        Assert.Equal(("", 1), (search.Text, h.Model.Items.Count));

        for (var i = 0; i < 30; i++) { await Load(h, a); h.Model.Clear.Execute(null); }
        Assert.Equal(MainViewModel.MaxUndoSteps, h.Model.UndoSteps);
        for (var i = 0; i < 4; i++)
        {
            await h.Model.AddLines(Enumerable.Range(0, 10_000).Select(n => $@"C:\pathly-no-such-folder\{n}.txt"));
            h.Model.Clear.Execute(null);
        }
        Assert.True(h.Model.UndoSteps == 2, "Large lists must not pile up in memory.");
        Assert.False(Directory.EnumerateFiles(Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR")!).Any(f => File.ReadAllText(f).Contains("a.txt")), "History must stay in memory.");
    }

    // ---------- Details ----------

    private static async Task Details_show_everything_known_and_hide_private_parts(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        await Load(h, t.File("a.txt", new string('x', 1536)), t.At("gone.txt"), server.Base + "/ok.txt?token=secret");
        var list = h.Get<ResultsList>("Results");
        h.Select(h.Item("a.txt"));
        list.Focus();
        await h.Press(Key.Enter, ModifierKeys.Alt);
        await h.DialogOpen();
        var dialog = (DetailsDialog)h.Model.Dialog!;
        string? Row(string label) => dialog.Rows.FirstOrDefault(r => r.Label == label)?.Value;
        await Harness.Until(() => Row("Type") is not null, "the details");
        Assert.Equal((t.Root, "Found"), (Row("Location"), Row("Status")));
        Assert.True(Row("Size")!.StartsWith("1") && Row("Size")!.Contains($"({1536:N0} bytes)"), Row("Size")!);
        Assert.NotNull(Row("Created")); Assert.NotNull(Row("Modified"));
        await h.Click("DetailsCopy");
        Assert.Equal(t.At("a.txt"), Clipboard.GetText());
        File.Delete(t.At("a.txt"));
        await h.Click("DetailsRecheck");
        await Harness.Until(() => Row("Status") == "Missing", "the recheck to show");
        await h.Press(Key.Escape);
        Assert.Null(h.Model.Dialog);

        h.Select(h.Item("ok.txt"));
        await Harness.Idle();
        await h.Choose("MoreButton", "Details");
        await h.DialogOpen();
        dialog = (DetailsDialog)h.Model.Dialog!;
        Assert.DoesNotContain(dialog.Rows, r => r.Value.Contains("secret"));
        Assert.NotNull(Row("Size"));
        await h.Click("DetailsPrivate");
        Assert.Contains("secret", Row("Address"));
        dialog.Dismiss();
    }

    // ---------- Import, locate, settings ----------

    private static async Task An_exported_csv_can_be_imported_again_and_is_rechecked(Harness h, TempFolder t)
    {
        await Load(h, t.File("comma, \"quote\" ü.txt".Replace("\"", "'")), t.File(@"dir\=1+1.txt"), t.At("gone.txt"));
        h.Model.PickSaveFile = (_, _) => t.At("list.csv");
        await h.Choose("ListMenuButton", "Export as CSV");
        await Harness.Until(() => File.Exists(t.At("list.csv")) && h.Model.Notification?.Kind == NoticeKind.Success, "the export");
        var before = h.Model.Items.Select(i => i.FullText).ToList();
        File.Delete(before[0]);
        File.WriteAllText(t.At("gone.txt"), "back");
        h.Model.Clear.Execute(null);
        h.Model.PickTextFile = () => t.At("list.csv");
        await h.Choose("BrowseButton", "Import a list");
        await Harness.Until(() => h.Model.Items.Count > 0, "the import");
        await h.Checked();
        Assert.Equal(before, h.Model.Items.Select(i => i.FullText));
        Assert.Equal(["Missing", "Found", "Found"], h.Model.Items.Select(i => i.StatusText)); // the file said otherwise

        h.Model.Clear.Execute(null);
        h.Model.PickTextFile = () => t.File("other.csv", $"Alpha,Beta\r\nC:\\old,{t.At("gone.txt")}\r\nC:\\older,\r\n");
        h.Model.Import.Execute(null);
        await h.DialogOpen();
        ((ColumnDialog)h.Model.Dialog!).Options.Single(o => o.Name == "Beta").Choose.Execute(null);
        await Harness.Until(() => h.Model.Items.Count == 1, "the chosen column");
        await h.Checked();
        Assert.Contains("1 row without a path skipped", h.Model.Notification!.Text);

        h.Model.PickTextFile = () => t.File("broken.csv", "Path\r\n\"C:\\never closed");
        h.Model.Import.Execute(null);
        await Harness.Until(() => h.Model.Notification?.Kind == NoticeKind.Error, "the malformed file to be reported");
        Assert.Single(h.Model.Items);
    }

    private static async Task Locating_says_when_there_are_more_matches_and_can_load_them(Harness h, TempFolder t)
    {
        using var server = new TestServer();
        for (var i = 0; i < 130; i++) t.File($@"many\{i:000}\same.txt");
        t.File(@"many\one.txt");
        await Load(h, t.At("same.txt"), t.At("one.txt"), server.Base + "/missing.txt");
        Assert.Contains("(2)", h.Model.LocateMissingText); // the missing web page can't be searched for
        Assert.Contains("(3)", h.Model.SelectMissingText);
        h.Model.PickFolders = _ => [t.At("many")];
        await h.Choose("ListMenuButton", "Locate missing");
        await h.DialogOpen();
        var dialog = (LocateDialog)h.Model.Dialog!;
        await Harness.Until(() => dialog.IsIdle && dialog.HasRows, "the search");
        LocateGroup Group(string name) => dialog.Rows.OfType<LocateGroup>().Single(g => g.Name == name);
        Assert.Equal((100, "100 of 130 matches shown"), (Group("same.txt").Candidates.Count, Group("same.txt").CountText));
        Assert.Equal("1 match", Group("one.txt").CountText);
        Group("same.txt").Candidates[3].IsChosen = true;
        await h.Click("LocateMore");
        await Harness.Until(() => dialog.IsIdle && !dialog.HasMore, "the rest");
        Assert.Equal((130, "130 matches"), (Group("same.txt").Candidates.Count, Group("same.txt").CountText));
        Assert.True(Group("same.txt").Candidates[3].IsChosen, "Loading more must keep the choice.");
        Assert.Equal(130, Group("same.txt").Candidates.Select(c => c.Path).Distinct().Count());
        dialog.Dismiss();
        await Harness.Idle();
        Assert.All(h.Model.Items, i => Assert.Equal(Availability.Missing, i.Status));
    }

    private static Task Damaged_settings_fall_back_to_the_defaults(Harness h, TempFolder t)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("PATHLY_SETTINGS_DIR")!, "settings.json");
        foreach (var damaged in new[] { "", "{", "null", "[1]", "{\"Theme\":99,\"Shortcut\":null,\"Destinations\":null,\"ColumnWidths\":null}", "{\"Theme\":\"zzz\"}" })
        {
            File.WriteAllText(file, damaged);
            var settings = Settings.Load();
            Assert.Equal((AppTheme.System, true, "Ctrl+Alt+P", 0), (settings.Theme, settings.CollapseInput, settings.Shortcut, settings.Destinations.Count));
        }
        // Folders from a file edited by hand aren't used unless remembering them is turned on.
        File.WriteAllText(file, "{\"RememberDestinations\":false,\"Destinations\":[\"C:\\\\x\"]}");
        Assert.Empty(Settings.Load().Destinations);
        new Settings { Theme = AppTheme.Dark }.Save();
        Assert.Equal(AppTheme.Dark, Settings.Load().Theme);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)); // no temporary files are left
        return Task.CompletedTask;
    }

    /// <summary>Set PATHLY_MENU_PICTURE to a file name to see what the menu looks like.</summary>
    private static async Task The_list_menu_opens_its_submenus(Harness h, TempFolder t)
    {
        ThemeService.Apply(AppTheme.Dark);
        await Load(h, t.File("a.txt"), t.At("gone.txt"));
        ContextMenu? menu = null;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((_, e) => menu = (ContextMenu)e.OriginalSource));
        await h.Click("ListMenuButton");
        await Harness.Until(() => menu is not null, "the menu");
        var parents = menu!.Items.OfType<MenuItem>().Where(i => i.HasItems).ToList();
        Assert.Equal(["Select", "Copy as text", "Add to list", "Export"], parents.Select(i => (string)i.Header));
        foreach (var parent in parents)
        {
            parent.IsSubmenuOpen = true;
            await Harness.Until(() => parent.Items.OfType<MenuItem>().First().IsVisible, "the submenu of " + parent.Header);
            Assert.True(parent.Items.OfType<MenuItem>().First().ActualWidth > 100);
            foreach (var item in new[] { parent, parent.Items.OfType<MenuItem>().First() })
                Assert.Equal(h.Window.FindResource("Text"), item.Foreground); // readable on the dark menu too
            if (parent != parents[^1]) parent.IsSubmenuOpen = false;
        }
        if (Environment.GetEnvironmentVariable("PATHLY_MENU_PICTURE") is { } file)
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var d = visual.RenderOpen())
            {
                double x = 0;
                foreach (var root in new[] { menu, (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(parents[^1].Items.OfType<MenuItem>().First()) })
                {
                    d.DrawRectangle(new System.Windows.Media.VisualBrush(root) { Stretch = System.Windows.Media.Stretch.None }, null, new Rect(x, 0, root.ActualWidth, root.ActualHeight));
                    x += root.ActualWidth + 10;
                }
            }
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(720, 480, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            picture.Render(visual);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            await using var output = File.Create(file);
            encoder.Save(output);
        }
        menu.IsOpen = false;
        ThemeService.Apply(AppTheme.System);
        await Harness.Idle();
    }

    // ---------- Sort and check fast paths ----------

    private static async Task Sorting_while_checks_are_still_running_shows_the_final_order(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 200).Select(i => t.File($"file{i:000}.txt")).ToArray();
        _ = h.Model.AddLines(files);
        await Task.Delay(30);
        Assert.True(h.Model.IsChecking);
        h.Model.SortBy(SortColumn.Name);
        await h.Checked();
        await Harness.Idle();
        var names = h.Model.View.Cast<ResultItem>().Select(i => i.Name).ToList();
        var sorted = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(sorted, names);
    }

    private static async Task Two_quick_sort_clicks_last_one_wins(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 100).Select(i => t.File($"item{i:000}.txt")).ToArray();
        await Load(h, files);
        h.Model.SortBy(SortColumn.Name);
        h.Model.SortBy(SortColumn.Name);
        await Harness.Idle();
        await Task.Delay(100);
        await Harness.Idle();
        Assert.True(h.Model.SortDescending);
        var names = h.Model.View.Cast<ResultItem>().Select(i => i.Name).ToList();
        var sorted = names.OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(sorted, names);
    }

    private static async Task Clear_while_sort_is_running_does_not_crash(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 500).Select(i => t.File($"z{i:000}.txt")).ToArray();
        await Load(h, files);
        h.Model.SortBy(SortColumn.Name);
        h.Model.Clear.Execute(null);
        await Harness.Idle();
        Assert.Equal(0, h.Model.Items.Count);
        Assert.Equal(0, h.Model.View.Count);
    }

    private static async Task Undo_while_sort_is_active_restores_entries(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 50).Select(i => t.File($"u{i:00}.txt")).ToArray();
        await Load(h, files);
        h.Model.SortBy(SortColumn.Name);
        await Harness.Idle();
        await Task.Delay(100);
        await Harness.Idle();
        h.Select(h.Item("u00.txt"));
        await Harness.Idle();
        h.Model.RemoveSelected.Execute(null);
        await Harness.Idle();
        Assert.Equal(49, h.Model.Items.Count);
        h.Model.UndoList.Execute(null);
        await h.Checked();
        Assert.Equal(50, h.Model.Items.Count);
    }

    private static async Task BeginCheckSilent_leaves_no_stale_status(Harness h, TempFolder t)
    {
        var existing = Enumerable.Range(0, 50).Select(i => t.File($"s{i:00}.txt")).ToArray();
        var missing = Enumerable.Range(0, 50).Select(i => t.At($"gone{i:00}.txt")).ToArray();
        await Load(h, [.. existing, .. missing]);
        Assert.All(h.Model.Items.Where(i => i.Name.StartsWith("s")), i => Assert.Equal(Availability.Found, i.Status));
        Assert.All(h.Model.Items.Where(i => i.Name.StartsWith("gone")), i => Assert.Equal(Availability.Missing, i.Status));
        h.Model.RecheckAll.Execute(null);
        await h.Checked();
        Assert.All(h.Model.Items.Where(i => i.Name.StartsWith("s")), i => Assert.Equal(Availability.Found, i.Status));
        Assert.All(h.Model.Items.Where(i => i.Name.StartsWith("gone")), i => Assert.Equal(Availability.Missing, i.Status));
    }

    private static async Task Selection_survives_sort_refresh(Harness h, TempFolder t)
    {
        var files = Enumerable.Range(0, 20).Select(i => t.File($"sel{i:00}.txt")).ToArray();
        await Load(h, files);
        var list = h.Get<ResultsList>("Results");
        h.Select(h.Item("sel05.txt"), h.Item("sel10.txt"));
        await Harness.Idle();
        Assert.Equal(2, h.Model.Selection.Count);
        h.Model.SortBy(SortColumn.Name);
        await Harness.Idle();
        await Task.Delay(100);
        await Harness.Idle();
        Assert.Equal(2, list.SelectedItems.Count);
        Assert.Contains(h.Item("sel05.txt"), list.SelectedItems.Cast<ResultItem>());
        Assert.Contains(h.Item("sel10.txt"), list.SelectedItems.Cast<ResultItem>());
    }

    private static async Task Sort_by_size_status_and_modified_while_checks_are_updating(Harness h, TempFolder t)
    {
        var existing = Enumerable.Range(0, 7000).Select(i => t.File($"e{i:00000}.txt", new string('x', i % 500))).ToArray();
        var missing = Enumerable.Range(0, 3000).Select(i => t.At($"m{i:00000}.txt")).ToArray();
        _ = h.Model.AddLines([.. existing, .. missing]);
        await Task.Delay(20);
        Assert.True(h.Model.IsChecking);

        foreach (var column in new[] { SortColumn.Size, SortColumn.Status, SortColumn.Modified })
        {
            h.Model.SortBy(column);
            await Task.Delay(10);
            h.Model.SortBy(column); // descending
        }

        await h.Checked();
        await Harness.Idle();
        await Task.Delay(100);
        await Harness.Idle();

        // The final sort is Modified descending. Verify no crash and correct item count.
        Assert.Equal(SortColumn.Modified, h.Model.Sort);
        Assert.True(h.Model.SortDescending);
        Assert.Equal(10000, h.Model.Items.Count);
        Assert.True(h.Model.HasVisibleResults);

        // Verify the view is actually sorted: modified values must be in descending order (nulls at end).
        var items = h.Model.View.Cast<ResultItem>().ToList();
        for (var i = 1; i < items.Count; i++)
        {
            var prev = items[i - 1].Result.Modified;
            var curr = items[i].Result.Modified;
            if (prev is not null && curr is not null)
                Assert.True(prev >= curr, $"Row {i}: {prev} should be >= {curr}");
        }
    }

    private static async Task Filter_sort_recheck_updates_state_after_items_change_group(Harness h, TempFolder t)
    {
        // Start with 50 existing files and 50 that will initially be missing.
        var existing = Enumerable.Range(0, 50).Select(i => t.File($"a{i:00}.txt")).ToArray();
        var willAppear = Enumerable.Range(0, 50).Select(i => t.At($"b{i:00}.txt")).ToArray();
        await Load(h, [.. existing, .. willAppear]);

        // Sort by status (Found before Missing), filter to Missing.
        h.Model.SortBy(SortColumn.Status);
        await Harness.Idle();
        await Task.Delay(100);
        await Harness.Idle();
        var missingFilter = h.Model.Filters.First(f => f.Filter == ResultFilter.Missing);
        missingFilter.Select.Execute(null);
        await Harness.Idle();
        Assert.Equal(50, h.Model.View.Count);

        // Create the missing files so they change group on recheck.
        foreach (var path in willAppear) File.WriteAllText(path, "now exists");
        h.Model.RecheckAll.Execute(null);
        await h.Checked();
        await Harness.Idle();
        await Task.Delay(200);
        await Harness.Idle();

        // With the Missing filter still active, all 50 items moved to Found — view should be empty.
        Assert.Equal(0, h.Model.View.Count);
        Assert.False(h.Model.HasVisibleResults, "HasVisibleResults should be false when filter hides all items");
        Assert.Equal(0, h.Model.Filters.First(f => f.Filter == ResultFilter.Missing).Count);
        Assert.Equal(100, h.Model.Filters.First(f => f.Filter == ResultFilter.Files).Count);

        // Switch to Files filter — should show all 100 items in correct sort order.
        var filesFilter = h.Model.Filters.First(f => f.Filter == ResultFilter.Files);
        filesFilter.Select.Execute(null);
        await Harness.Idle();
        Assert.Equal(100, h.Model.View.Count);
        Assert.True(h.Model.HasVisibleResults);

        // Commands should reflect the visible state.
        Assert.True(h.Model.Clear.CanExecute(null));
    }

    private static async Task Headers_align_with_cell_content(Harness h, TempFolder t)
    {
        await Load(h, Enumerable.Range(0, 10).Select(i => t.File($"file{i:00}.txt")).ToArray());
        var list = h.Get<ResultsList>("Results");
        var view = (GridView)list.View;
        var item = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        var presenter = Harness.Descendants<GridViewRowPresenter>(item).First();
        var headers = Harness.Descendants<GridViewColumnHeader>(list)
            .Where(gh => gh.Role != GridViewColumnHeaderRole.Padding && gh.IsVisible).ToList();
        var problems = new List<string>();

        for (var pass = 0; pass < 2; pass++)
        {
            var label = pass == 0 ? "default" : "resized";
            for (var ci = 0; ci < view.Columns.Count; ci++)
            {
                var col = view.Columns[ci];
                var header = headers.FirstOrDefault(gh => gh.Column == col);
                if (header is null) continue;

                FrameworkElement? hc = Harness.Descendants<CheckBox>(header).FirstOrDefault()
                    ?? (FrameworkElement?)Harness.Descendants<ContentPresenter>(header).FirstOrDefault();
                var cell = System.Windows.Media.VisualTreeHelper.GetChild(presenter, ci) as FrameworkElement;
                FrameworkElement? cc = cell is null ? null
                    : (Harness.Descendants<CheckBox>(cell).FirstOrDefault()
                        ?? Harness.Descendants<Image>(cell).FirstOrDefault()
                        ?? (FrameworkElement?)Harness.Descendants<TextBlock>(cell).FirstOrDefault());
                if (hc is null || cc is null) continue;

                var hb = hc.TransformToAncestor(list).TransformBounds(new Rect(hc.RenderSize));
                var cb = cc.TransformToAncestor(list).TransformBounds(new Rect(cc.RenderSize));

                if (header.HorizontalContentAlignment == System.Windows.HorizontalAlignment.Right)
                {
                    if (Math.Abs(hb.Right - cb.Right) > 1) problems.Add($"{label}: {header.Content} right off by {hb.Right - cb.Right:F1}");
                }
                else
                {
                    if (Math.Abs(hb.Left - cb.Left) > 1) problems.Add($"{label}: {header.Content ?? "Check"} left off by {hb.Left - cb.Left:F1}");
                }
            }

            if (pass == 0) { view.Columns[1].Width -= 100; await Harness.Idle(); }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static async Task Narrow_windows_show_the_location_under_the_name(Harness h, TempFolder t)
    {
        await Load(h, t.File("a.txt"));
        var list = h.Get<ResultsList>("Results");
        bool Shows() => Harness.Descendants<MiddleEllipsisText>(list).Any(e => e.IsVisible && e.Text == t.Root);
        var row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        Assert.True(Shows() && row.ActualHeight == 36);
        h.Window.Width = 600;
        await Harness.Idle();
        Assert.True(Shows() && ((ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight == 44);
        h.Model.ShowLocation = false;
        await Harness.Idle();
        Assert.False(Shows());
    }
}
