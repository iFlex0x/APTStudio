# Audio test fixtures

`tone-22050-mono.ogg` is a synthetic one-second 440 Hz sine wave at 22050 Hz mono,
encoded with libvorbis. It contains no recorded or game content.

Regenerate with ffmpeg:

```
ffmpeg -f lavfi -i "sine=frequency=440:sample_rate=22050:duration=1.0" \
    -ac 1 -c:a libvorbis -q:a 1 -map_metadata -1 -fflags +bitexact \
    tone-22050-mono.ogg
```

These fixtures drive fake-device tests. A real WinMM device smoke test is not part of
the automated suite.
