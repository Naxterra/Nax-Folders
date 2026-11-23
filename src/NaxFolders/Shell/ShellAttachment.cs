using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NaxFolders.Services;

namespace NaxFolders.Shell;

/// <summary>
/// Owns one authenticated attachment to Explorer: a content-free channel-named copy of the shell module, a one-shot
/// current-user named pipe that hands the anonymous shared-memory handle and per-session token to Explorer, and the
/// target list handle and Explorer process ID.
/// </summary>
internal sealed class ShellAttachment : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _cancel = new();
    private int _disposed;

    public string Module { get; }
    public IntPtr List { get; }
    public uint ExplorerPid { get; }
    public long Token { get; }

    public ShellAttachment(string modulePath, string channel, IntPtr list, uint explorerPid)
    {
        List = list;
        ExplorerPid = explorerPid;
        Token = GenerateToken();
        Module = StageModule(modulePath, channel);
        _pipe = new NamedPipeServerStream(
            ShellProtocol.PipePrefix + channel,
            PipeDirection.Out,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    public async Task ServeAsync(MemoryMappedFile mapping, IntPtr controllerWindow)
    {
        try
        {
            while (!_cancel.IsCancellationRequested)
            {
                await _pipe.WaitForConnectionAsync(_cancel.Token).ConfigureAwait(false);
                bool accepted = GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out uint clientPid) && clientPid == ExplorerPid;
                if (!accepted)
                {
                    if (_pipe.IsConnected) _pipe.Disconnect();
                    continue;
                }
                bool addedRef = false;
                try
                {
                    mapping.SafeMemoryMappedFileHandle.DangerousAddRef(ref addedRef);
                    byte[] payload = new byte[24];
                    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(0, 8), mapping.SafeMemoryMappedFileHandle.DangerousGetHandle().ToInt64());
                    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(8, 8), controllerWindow.ToInt64());
                    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(16, 8), Token);
                    await _pipe.WriteAsync(payload, _cancel.Token).ConfigureAwait(false);
                    await _pipe.FlushAsync(_cancel.Token).ConfigureAwait(false);
                    _pipe.WaitForPipeDrain();
                }
                finally
                {
                    if (addedRef) mapping.SafeMemoryMappedFileHandle.DangerousRelease();
                    if (_pipe.IsConnected) _pipe.Disconnect();
                }
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cancel.Cancel(); } catch (ObjectDisposedException) { }
        _pipe.Dispose();
        _cancel.Dispose();
    }

    private static long GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[8];
        long token;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            token = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        }
        while ((token >> 16) == 0);
        return token;
    }

    private static string StageModule(string modulePath, string channel)
    {
        string folder = Path.Combine(Log.DataFolder, "shell");
        Directory.CreateDirectory(folder);
        string copy = Path.Combine(folder, $"NaxFolders.Shell-{channel}.dll");
        if (!File.Exists(copy) || !SHA256.HashData(File.ReadAllBytes(copy)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(modulePath))))
        {
            string temporary = copy + ".tmp";
            try
            {
                File.Copy(modulePath, temporary, overwrite: true);
                File.Move(temporary, copy, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
                throw;
            }
        }
        foreach (string old in Directory.GetFiles(folder, "NaxFolders.Shell-*.dll"))
        {
            if (string.Equals(old, copy, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still loaded in Explorer; removed after the next Explorer restart.
            }
        }
        return copy;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);
}
