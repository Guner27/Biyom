using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Biyom;

internal static class DownloadFileActions
{
    internal static bool Open(Window owner, string path, bool chooseApplication, DownloadJob? job = null) =>
        Run(owner, job, chooseApplication ? "open-with" : "open-file", () =>
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Kaydedilen dosya bu konumda bulunamadı.");
        if (!chooseApplication)
        {
            using var launched = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        var info = new OpenAsInfo { File = path, Flags = 4 }; // OAIF_EXEC
        int result = SHOpenWithDialog(new WindowInteropHelper(owner).Handle, ref info);
        if (result is unchecked((int)0x800704C7) or unchecked((int)0x80004004)) return false;
        Marshal.ThrowExceptionForHR(result);
        return result == 0;
    });

    internal static bool OpenFolder(Window owner, string folder, DownloadJob? job = null) => Run(owner, job, "open-folder", () =>
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Kayıt klasörü bulunamadı.");
        using var launched = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        return true;
    });

    private static bool Run(Window owner, DownloadJob? job, string stage, Func<bool> action)
    {
        try { return action(); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or ExternalException)
        {
            DownloadStorage.Log(job, ex, stage);
            MessageBox.Show(owner, ex.Message, "Dosya açılamadı");
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        public string File;
        public string? Class;
        public uint Flags;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenWithDialog(IntPtr parent, ref OpenAsInfo info);
}
