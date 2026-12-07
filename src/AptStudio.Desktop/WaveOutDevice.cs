// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace AptStudio.Desktop;

/// <summary>
/// Narrow seam over the winmm waveOut calls. Each member returns the raw
/// MMRESULT so playback can base buffer ownership on the driver's response.
/// </summary>
internal interface IWaveOutDevice
{
    int Open(out IntPtr handle, ref WaveFormatEx format);

    int PrepareHeader(IntPtr handle, IntPtr header);

    int Write(IntPtr handle, IntPtr header);

    int UnprepareHeader(IntPtr handle, IntPtr header);

    int Reset(IntPtr handle);

    int Pause(IntPtr handle);

    int Restart(IntPtr handle);

    int GetPosition(IntPtr handle, ref WavePosition position);

    int Close(IntPtr handle);
}

internal sealed class WinMmWaveOutDevice : IWaveOutDevice
{
    private const uint WaveMapper = unchecked((uint)-1);
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    public int Open(out IntPtr handle, ref WaveFormatEx format) =>
        WaveOutOpen(out handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0);

    public int PrepareHeader(IntPtr handle, IntPtr header) =>
        WaveOutPrepareHeader(handle, header, HeaderSize);

    public int Write(IntPtr handle, IntPtr header) =>
        WaveOutWrite(handle, header, HeaderSize);

    public int UnprepareHeader(IntPtr handle, IntPtr header) =>
        WaveOutUnprepareHeader(handle, header, HeaderSize);

    public int Reset(IntPtr handle) => WaveOutReset(handle);

    public int Pause(IntPtr handle) => WaveOutPause(handle);

    public int Restart(IntPtr handle) => WaveOutRestart(handle);

    public int GetPosition(IntPtr handle, ref WavePosition position) =>
        WaveOutGetPosition(handle, ref position, Marshal.SizeOf<WavePosition>());

    public int Close(IntPtr handle) => WaveOutClose(handle);

    [DllImport("winmm.dll", EntryPoint = "waveOutOpen")]
    private static extern int WaveOutOpen(
        out IntPtr device,
        uint deviceId,
        ref WaveFormatEx format,
        IntPtr callback,
        IntPtr instance,
        int flags);

    [DllImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    private static extern int WaveOutPrepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    private static extern int WaveOutUnprepareHeader(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll", EntryPoint = "waveOutWrite")]
    private static extern int WaveOutWrite(IntPtr device, IntPtr header, int size);

    [DllImport("winmm.dll", EntryPoint = "waveOutReset")]
    private static extern int WaveOutReset(IntPtr device);

    [DllImport("winmm.dll", EntryPoint = "waveOutPause")]
    private static extern int WaveOutPause(IntPtr device);

    [DllImport("winmm.dll", EntryPoint = "waveOutRestart")]
    private static extern int WaveOutRestart(IntPtr device);

    [DllImport("winmm.dll", EntryPoint = "waveOutGetPosition")]
    private static extern int WaveOutGetPosition(IntPtr device, ref WavePosition position, int size);

    [DllImport("winmm.dll", EntryPoint = "waveOutClose")]
    private static extern int WaveOutClose(IntPtr device);
}

internal static class WaveOutResult
{
    public const int NoError = 0;
}

[StructLayout(LayoutKind.Sequential, Size = 12)]
internal struct WavePosition
{
    public const uint Milliseconds = 1;
    public const uint Samples = 2;
    public const uint Bytes = 4;

    public uint Type;
    public uint Value;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WaveFormatEx
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort Size;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WaveHeader
{
    public const uint DoneFlag = 0x01;

    public IntPtr Data;
    public uint BufferLength;
    public uint BytesRecorded;
    public IntPtr User;
    public uint Flags;
    public uint Loops;
    public IntPtr Next;
    public IntPtr Reserved;

    public static bool IsDone(IntPtr header) =>
        (Marshal.PtrToStructure<WaveHeader>(header).Flags & DoneFlag) != 0;
}
