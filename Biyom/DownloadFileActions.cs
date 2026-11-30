using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Biyom;

internal static class DownloadFileActions
{
    internal static void Open(Window owner, string path, bool chooseApplication) => Run(owner, () =>
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Kaydedilen dosya bu konumda bulunamadı.");
        if (!chooseApplication)
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        var info = new OpenAsInfo { File = path, Flags = 4 }; // OAIF_EXEC
        int result = SHOpenWithDialog(new WindowInteropHelper(owner).Handle, ref info);
        if (result != unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(result);
    });

    internal static void OpenFolder(Window owner, string folder) => Run(owner, () =>
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Kayıt klasörü bulunamadı.");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    });

    private static void Run(Window owner, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or ExternalException)
        { MessageBox.Show(owner, ex.Message, "Dosya açılamadı"); }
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
