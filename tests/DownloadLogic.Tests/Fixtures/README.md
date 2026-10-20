# Audio storage fixture

`audio-source.m4a` is an original, synthetic one-second 440 Hz sine wave encoded as AAC.
It contains no downloaded music. The regression checks compare MP4 `mdat` payloads before
and after the production metadata writer to detect any change to the encoded audio.
FFmpeg is only needed to regenerate this fixture, not to run the app or the tests:

```powershell
ffmpeg -f lavfi -i "sine=frequency=440:duration=1" -c:a aac -b:a 192k -map_metadata -1 audio-source.m4a
```

Large artwork fixtures pad the existing tiny test PNG to exercise the embedded size limit.
Desktop tests do not exercise Android's native image resizing; they check the size guard
that also applies if a platform image processor returns an oversized result.
