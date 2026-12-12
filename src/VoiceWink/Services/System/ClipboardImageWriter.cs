using System.Runtime.InteropServices;
using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Services.System;

/// <summary>One open clipboard per attempt, one movable handle per image format.</summary>
internal static class ClipboardImageWriter
{
    private static ILogger Logger => Log.ForContext(typeof(ClipboardImageWriter));

    internal static uint RegisterPng(byte[]? png)
    {
        if (png is not { Length: > 0 }) return 0;
        var format = NativeInterop.RegisterClipboardFormat("PNG");
        if (format == 0)
        {
            var error = Marshal.GetLastWin32Error();
            Logger.Warning("Clipboard PNG registration failed, using DIB (Win32={Error})", error);
        }
        return format;
    }

    // Offer PNG first for clients such as Edge. DIB remains the baseline for older targets.
    internal static ClipboardWriteStep Write(ClipboardDib image, uint pngFormat,
        Func<uint, byte[], ClipboardWriteStep> setBytes)
    {
        if (pngFormat != 0 && image.Png is { Length: > 0 } png)
        {
            var step = setBytes(pngFormat, png);
            // A lost clipboard requires RunWrite to reopen and republish both formats.
            if (!step.Ok && step.Win32Error == ClipboardAccess.ErrorClipboardNotOpen) return step;
        }
        return setBytes(NativeInterop.CF_DIB, image.Bytes);
    }

    internal static ClipboardWriteStep SetBytes(uint format, byte[] bytes)
    {
        var description = format == NativeInterop.CF_DIB ? "image DIB" : "image PNG";
        // Readers can copy GlobalSize bytes, including any padding after the payload.
        var handle = NativeInterop.GlobalAlloc(NativeInterop.GMEM_MOVEABLE | NativeInterop.GMEM_ZEROINIT,
            (UIntPtr)bytes.Length);
        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            Logger.Warning("GlobalAlloc failed for {Description}, Win32={Error}", description, error);
            return ClipboardWriteStep.Failed(0);
        }

        var ptr = NativeInterop.GlobalLock(handle);
        if (ptr == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            NativeInterop.GlobalFree(handle);
            Logger.Warning("GlobalLock failed for {Description}, Win32={Error}", description, error);
            return ClipboardWriteStep.Failed(0);
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        catch
        {
            NativeInterop.GlobalUnlock(handle);
            NativeInterop.GlobalFree(handle);
            throw;
        }
        NativeInterop.GlobalUnlock(handle);
        // SetHandle transfers ownership to Windows or frees the handle on refusal.
        return ClipboardAccess.SetHandle(format, handle, description, out var setError)
            ? ClipboardWriteStep.Succeeded
            : ClipboardWriteStep.Failed(setError);
    }
}
