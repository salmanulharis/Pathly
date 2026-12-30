using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Pathly.Core.Native;

namespace Pathly.Core.Operations;

/// <summary>Opens items only in response to an explicit user action.</summary>
public static class ShellLauncher
{
    /// <returns>Null on success, otherwise the reason.</returns>
    public static Task<string?> OpenAsync(string path) => StaRunner.RunAsync(() =>
        Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }));

    public static Task<string?> OpenUrlAsync(Uri url) => StaRunner.RunAsync(() =>
        url.Scheme is "http" or "https" ? Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }) : "This link type isn’t supported.");

    private static string? Start(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info);
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return null; } // the user dismissed a Windows prompt
        catch (Win32Exception e) when (e.NativeErrorCode == 1155) { return "No app is set up to open this type of file."; }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return e.Message; }
    }

    /// <summary>Opens one Explorer window per parent folder with the items selected.</summary>
    /// <returns>Paths that couldn't be shown.</returns>
    public static Task<List<string>> RevealAsync(IReadOnlyList<string> paths) => StaRunner.RunAsync(() =>
    {
        var failed = new List<string>();
        foreach (var group in paths.GroupBy(p => Path.GetDirectoryName(p) ?? p, StringComparer.OrdinalIgnoreCase))
        {
            var pidls = new List<IntPtr>();
            try
            {
                if (NativeMethods.SHParseDisplayName(group.Key, IntPtr.Zero, out var folder, 0, out _) < 0) { failed.AddRange(group); continue; }
                pidls.Add(folder);
                var children = new List<IntPtr>();
                foreach (var path in group.Where(p => !PathRelations.AreEqual(p, group.Key)))
                {
                    if (NativeMethods.SHParseDisplayName(path, IntPtr.Zero, out var item, 0, out _) < 0) { failed.Add(path); continue; }
                    pidls.Add(item);
                    children.Add(NativeMethods.ILFindLastID(item));
                }
                // With no children the Shell would select the folder in its parent, so open drive roots directly.
                if (children.Count == 0) { if (Start(new ProcessStartInfo(group.Key) { UseShellExecute = true }) is not null) failed.AddRange(group); }
                else if (NativeMethods.SHOpenFolderAndSelectItems(folder, (uint)children.Count, [.. children], 0) < 0) failed.AddRange(group);
            }
            finally { pidls.ForEach(Marshal.FreeCoTaskMem); }
        }
        return failed;
    });
}
