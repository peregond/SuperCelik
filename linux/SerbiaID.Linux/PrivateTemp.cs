using System;
using System.IO;

namespace SerbiaID;

/// Temporary files that hold card data (the PDF handed to the viewer for printing). They live in a folder only the
/// user can open (the per-user runtime folder when there is one), each file is readable by the user only, and they are
/// removed when the app closes and, for leftovers of a crash, when the next one starts.
internal static class PrivateTemp
{
    private static string _dir;

    private static string Dir()
    {
        if (_dir != null) return _dir;
        var root = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) root = Path.GetTempPath();
        var dir = Path.Combine(root, "supercelik-" + Environment.UserName);
        Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);   // also when it already existed
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
        return _dir = dir;
    }

    /// A path for a new PDF inside the private folder; the file is created empty with user-only permissions first.
    public static string NewPdfPath()
    {
        var path = Path.Combine(Dir(), $"{Guid.NewGuid():N}.pdf");
        using (new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        })) { }
        return path;
    }

    /// Removes the files left in the private folder (by this run or by a run that did not close properly).
    public static void Cleanup()
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            foreach (var r in new[] { root, Path.GetTempPath() })
            {
                if (string.IsNullOrEmpty(r)) continue;
                var dir = Path.Combine(r, "supercelik-" + Environment.UserName);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.pdf")) { try { File.Delete(f); } catch { } }
            }
        }
        catch { }
    }
}
