# Download quality and storage

New downloads save the original highest-bitrate audio-only M4A stream exposed by YouTube.
This is the existing Android format, now also used on Windows instead of converting to MP3.
There is no audio re-encoding, bitrate reduction, resampling, or FFmpeg download. Older MP3
downloads remain playable. Existing downloaded files are not rewritten.

The stream is already compressed AAC audio, not a lossless studio recording. Preserving it
avoids any **additional** quality loss; it cannot restore information removed upstream.
"Highest bitrate" here means the highest available M4A stream, not a perceptual ranking
across every codec or language YouTube may expose.

## What becomes smaller

Previously, the original cover image (up to 4 MiB) could be embedded inside each song in
addition to the app's separate cached thumbnail. New downloads embed a thumbnail with at
most 512 pixels on the longest edge, encoded as JPEG at quality 85 on supported platforms.
The embedded image is capped at 128 KiB. If normalization still exceeds that budget or
produces an unsupported image type, it is omitted from the audio file; the app can display
its separate cached cover. Title and artist metadata are retained.

Only the artwork is compressed further. The encoded audio samples are unchanged. Savings
depend on the original image: a track that already has a small cover may barely shrink.

## Why a song can still use about 5 MB

Five minutes at 128 kbps uses about 4.8 MB of encoded audio, before container and metadata
overhead (`300 seconds × 128,000 bits/second ÷ 8`). That is expected for this quality level.

There is no promised substantial, lossless reduction of an already compressed AAC stream.
Converting it to a lower bitrate would discard more audio information. Converting decoded
audio to FLAC does not recover lost information and is not a practical space-saving policy
for these downloads. Choosing a different original codec is a separate quality/compatibility
decision, not a guarantee of identical sound at a smaller size.

## Verification

The offline regression suite includes a synthetic AAC fixture. It checks that the production
metadata writer preserves the entire MP4 `mdat` audio payload, duration, sample rate, and
channel count, and that large artwork cannot bypass the embedded size limit. Existing retry,
failed metadata, temporary-file cleanup, migration, and collection checks also run.
Android builds compile the native thumbnail resizing path; playback and the actual native
image output still need physical-device verification.

References: [YoutubeExplode original stream downloads](https://github.com/Tyrrrz/YoutubeExplode#downloading-video-streams),
[FLAC FAQ](https://xiph.org/flac/faq.html), and [Opus codec](https://opus-codec.org/).
