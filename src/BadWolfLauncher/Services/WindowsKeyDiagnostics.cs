using System;
using System.IO;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace BadWolfLauncher.Services;

// Local bounded log of Win events and launcher lifecycle only.
// File IO never runs inside the low-level keyboard callback.
internal sealed class WindowsKeyDiagnostics : IDisposable
{
    private readonly Channel<string> _lines = Channel.CreateBounded<string>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            AllowSynchronousContinuations = false
        });
    private readonly Task _writer;

    internal WindowsKeyDiagnostics(string path)
    {
        _writer = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, "", Encoding.UTF8);
                await foreach (var line in _lines.Reader.ReadAllAsync())
                {
                    if (new FileInfo(path).Length >= 256 * 1024)
                    {
                        File.Move(path, path + ".old", overwrite: true);
                        File.WriteAllText(path, "", Encoding.UTF8);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("Windows-key diagnostics: " + ex.Message);
            }
        });
    }

    internal void Write(string message) =>
        _lines.Writer.TryWrite($"{DateTimeOffset.Now:O} {message}");

    public void Dispose()
    {
        _lines.Writer.TryComplete();
        try { _writer.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }
}
