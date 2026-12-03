// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using AptStudio.Core.Audio;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.Tests.Browser;

public sealed class AudioConversionTests : IDisposable
{
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(),
        "aptstudio-audio-conversion",
        Guid.NewGuid().ToString("N"));

    public AudioConversionTests()
    {
        Directory.CreateDirectory(_scratch);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void RejectsAnOversizedExtentBeforeAllocatingTheBody()
    {
        string path = Path.Combine(_scratch, "oversized.pck");
        File.WriteAllBytes(path, [0]);
        AudioEntry media = Entry(
            path, offset: 0, size: WemConverter.MaxWemBytes + 1u);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BrowserForm.ConvertAudio(media, CancellationToken.None));

        Assert.Contains("retained limit", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsATruncatedPhysicalExtent()
    {
        string path = Path.Combine(_scratch, "truncated.pck");
        File.WriteAllBytes(path, new byte[10]);
        AudioEntry media = Entry(path, offset: 2, size: 16);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => BrowserForm.ConvertAudio(media, CancellationToken.None));

        Assert.Contains("outside the 10-byte stream", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreCanceledTokenStopsBeforeReadingTheBody()
    {
        string path = Path.Combine(_scratch, "canceled.pck");
        File.WriteAllBytes(path, new byte[128 * 1024]);
        AudioEntry media = Entry(path, offset: 0, size: 128 * 1024);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => BrowserForm.ConvertAudio(media, cancellation.Token));
    }

    private static AudioEntry Entry(string path, long offset, uint size) =>
        new(
            path,
            "TEST.PC.PCK",
            1,
            0x1234,
            offset,
            size,
            0,
            "en",
            new WemInfo(0xFFFF, 1, 44100, 0, null),
            null);
}
