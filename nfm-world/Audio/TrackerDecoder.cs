using System.Buffers;
using LibOpenMPT.NET;
using Maxine.Extensions.Collections;
using Microsoft.IO;

namespace NFMWorld.Audio;

/// <summary>
/// Decodes tracker/module formats (MOD, XM, IT, S3M, and more) to 16-bit PCM
/// using libopenmpt via LibOpenMPT.NET.
/// </summary>
public static unsafe class TrackerDecoder
{
    /// <summary>
    /// Default sample rate for tracker rendering. 44100 Hz is the standard
    /// for module playback quality.
    /// </summary>
    private const int DefaultSampleRate = 44100;

    /// <summary>
    /// Decode a tracker module from raw file data. Returns 16-bit stereo PCM
    /// rendered at 44100 Hz.
    /// </summary>
    public static DecodeResult Decode(Stream stream)
    {
        using var memoryStream = new RecyclableMemoryStream(MemoryManager.Manager, Guid.NewGuid(), "TrackerDecoder stream");
        stream.CopyTo(memoryStream);
        using var arr = SafeArrayPool<byte>.Shared.Rent((int)memoryStream.Length);
        memoryStream.GetReadOnlySequence().CopyTo(arr);

        return Decode(arr);
    }

    /// <summary>
    /// Decode a tracker module from raw file data. Returns 16-bit stereo PCM
    /// rendered at 44100 Hz.
    /// </summary>
    public static DecodeResult Decode(ReadOnlySpan<byte> fileData)
    {
        Module* mod = null;

        try
        {
            fixed (byte* pData = fileData)
            {
                // v1 rather than v2: same parser, fewer out-parameters, and no platform branch.
                // v2's extra error code/message are not surfaced anywhere, so it buys nothing.
                mod = NativeMethods.module_create_from_memory(
                    pData,
                    (nuint)fileData.Length,
                    null,
                    null, // no log callback
                    null // no ctls
                );

                if (mod == null)
                {
                    throw new InvalidOperationException("Failed to load tracker module.");
                }
            }

            // End the PCM at the first loop boundary before libopenmpt adds a fade.
            _ = NativeMethods.module_set_repeat_count(mod, 0);
            fixed (byte* key = "play.at_end"u8, value = "stop"u8)
                _ = NativeMethods.module_ctl_set_text(mod, (sbyte*)key, (sbyte*)value);

            var restartSeconds = GetRestartTime(mod);
            var durationSeconds = NativeMethods.module_get_duration_seconds(mod);
            var frameBudget = durationSeconds * DefaultSampleRate + DefaultSampleRate; // allowance for duration estimation

            if (!double.IsFinite(frameBudget) || frameBudget <= 0 || frameBudget > int.MaxValue / (sizeof(short) * 2))
                throw new InvalidDataException("Tracker module duration is out of range.");
            var totalFrames = (int)frameBudget;
            var totalFloatSamples = totalFrames * 2; // stereo interleaved

            // Render to float buffer first (higher quality internal processing)
            using var floatBuffer = SafeArrayPool<float>.Shared.Rent(totalFloatSamples);

            nuint totalFramesRead = 0;
            const int chunkFrames = 4096;

            fixed (float* pOut = floatBuffer)
            {
                while (totalFramesRead < (nuint)totalFrames)
                {
                    var remaining = (nuint)(totalFrames - (int)totalFramesRead);
                    var toRead = remaining < chunkFrames ? remaining : chunkFrames;

                    var framesRead = NativeMethods.module_read_interleaved_float_stereo(
                        mod,
                        DefaultSampleRate,
                        toRead,
                        pOut + (int)totalFramesRead * 2 // advance by frames*2 (stereo)
                    );

                    if (framesRead == 0)
                        break; // end of module

                    totalFramesRead += framesRead;
                }
            }

            // Trim buffer to actual rendered length
            var actualFloatSamples = (int)totalFramesRead * 2;
            var actualFloats = floatBuffer.AsSpan(0, actualFloatSamples);

            // Convert float [-1.0, 1.0] to 16-bit PCM
            var pcmData = SafeArrayPool<byte>.Shared.Rent(actualFloatSamples * 2);

            try
            {
                for (int i = 0; i < actualFloatSamples; i++)
                {
                    var sample = Math.Clamp(actualFloats[i], -1.0f, 1.0f);
                    var int16Sample = (short)(sample * short.MaxValue);
                    pcmData[i * 2] = (byte)(int16Sample & 0xFF);
                    pcmData[i * 2 + 1] = (byte)((int16Sample >> 8) & 0xFF);
                }

                var restartFrame = Math.Round(restartSeconds * DefaultSampleRate);
                var loopStartFrame = restartFrame > 0 && restartFrame < (double)totalFramesRead ? (uint)restartFrame : 0;

                return new DecodeResult(pcmData, DefaultSampleRate, AudioChannels.Stereo, true, loopStartFrame);
            }
            catch
            {
                pcmData.Dispose();

                throw;
            }
        }
        finally
        {
            if (mod != null)
            {
                NativeMethods.module_destroy(mod);
            }
        }
    }

    private static double GetRestartTime(Module* mod)
    {
        var subsong = NativeMethods.module_get_selected_subsong(mod);

        if (subsong < 0)
            return 0;

        var order = NativeMethods.module_get_restart_order(mod, subsong);
        var row = NativeMethods.module_get_restart_row(mod, subsong);

        return order >= 0 && row >= 0 ? NativeMethods.module_get_time_at_position(mod, order, row) : 0;
    }

    /// <summary>
    /// Returns true if the file extension indicates a supported tracker format.
    /// </summary>
    public static bool IsTrackerFormat(string extension)
    {
        var ext = extension.TrimStart('.').ToLowerInvariant();

        return ext is "mod" or "xm" or "it" or "s3m" or "mptm" or "stm" or "nst"
            or "mtm" or "669" or "amf" or "ams" or "dbm" or "digi"
            or "dmf" or "dsm" or "far" or "gdm" or "ice" or "imf"
            or "j2b" or "m15" or "mdl" or "med" or "mo3" or "mt2"
            or "okt" or "plm" or "psm" or "pt36" or "ptm" or "sfx"
            or "sfx2" or "st26" or "ult" or "wow" or "dSm" or "symmod";
    }
}
