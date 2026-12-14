using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BadWolfLauncher.Services;

// DPAPI CurrentUser scope, no UI and no machine-wide protection.
internal static class ShortcutNotesProtection
{
    private const string Prefix = "dpapi:";

    internal static string? Protect(string text)
    {
        if (text.Length == 0) return null;
        var bytes = Encoding.UTF8.GetBytes(text);
        try { return Prefix + Convert.ToBase64String(Transform(bytes, protect: true)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static string Unprotect(string? protectedNotes)
    {
        if (protectedNotes is null) return "";
        if (!protectedNotes.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("Unsupported private note format.");
        var bytes = Transform(Convert.FromBase64String(protectedNotes[Prefix.Length..]), protect: false);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        var source = new DataBlob { Size = input.Length, Data = Marshal.AllocHGlobal(input.Length) };
        DataBlob output = default;
        try
        {
            Marshal.Copy(input, 0, source.Data, input.Length);
            var success = protect
                ? CryptProtectData(ref source, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref source, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!success) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not process the private note.");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (source.Data != IntPtr.Zero)
            {
                Marshal.Copy(new byte[input.Length], 0, source.Data, input.Length);
                Marshal.FreeHGlobal(source.Data);
            }
            if (output.Data != IntPtr.Zero)
            {
                if (!protect && output.Size > 0) Marshal.Copy(new byte[output.Size], 0, output.Data, output.Size);
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("crypt32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
