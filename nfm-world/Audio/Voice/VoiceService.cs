using System.Numerics;
using NFMWorld.UI;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorld.Audio.Voice;

/// <summary>Owns voice capture processing and per-speaker decode/playback for one networked race.</summary>
public sealed class VoiceService : IDisposable
{
    private sealed class Speaker
    {
        public required Guid Id;
        public required VoiceOpusDecoder Decoder;
        public required VoiceJitterBuffer Jitter;
        public required IVoiceClip Clip;
        public long LastFrameMs;
    }

    private readonly Dictionary<Guid, Speaker> _speakers = [];
    private readonly Func<Guid, Vector3?> _positionProvider;
    private readonly Func<Guid, int> _accountProvider;

    public VoiceService(Func<Guid, Vector3?> positionProvider, Func<Guid, int> accountProvider)
    {
        _positionProvider = positionProvider;
        _accountProvider = accountProvider;
        Processor = new VoiceProcessor(VoiceCaptureFactory.Create());
        Processor.Start();
        SettingsMenu.VoiceCaptureDevices = () => Processor.CaptureDevices();
    }

    public static Action<Guid, int>? ToggleMuteRequested;

    private long _lastSentMs;

    /// <summary>The local player's id, so IsSpeaking can report own transmission (no decoded speaker entry exists for self).</summary>
    public Guid LocalPlayerId { get; set; }

    public void NoteSent() => _lastSentMs = System.Environment.TickCount64;

    public bool IsTransmitting => System.Environment.TickCount64 - _lastSentMs <= 300;

    public VoiceProcessor Processor { get; }

    public bool ServerMuted => Processor.ServerMuted;

    public void SetServerMuted(bool muted) => Processor.ServerMuted = muted;

    public static bool IsMutedByMe(Guid playerId, int accountId) =>
        accountId != 0
            ? SettingsMenu.MutedVoiceAccounts.Contains(accountId)
            : SettingsMenu.MutedVoiceGuests.Contains(playerId);

    public static void ToggleMuteStatic(Guid playerId, int accountId)
    {
        if (accountId != 0)
        {
            if (!SettingsMenu.MutedVoiceAccounts.Remove(accountId))
                SettingsMenu.MutedVoiceAccounts.Add(accountId);
        }
        else if (!SettingsMenu.MutedVoiceGuests.Remove(playerId))
        {
            SettingsMenu.MutedVoiceGuests.Add(playerId);
        }

        SettingsMenu.SaveConfig();
    }

    public void ToggleMute(Guid playerId, int accountId)
    {
        ToggleMuteStatic(playerId, accountId);
        if (IsMutedByMe(playerId, accountId) && _speakers.Remove(playerId, out var speaker))
            speaker.Clip.Dispose();
    }

    public bool IsSpeaking(Guid playerId)
    {
        if (playerId == LocalPlayerId && LocalPlayerId != Guid.Empty)
            return IsTransmitting && !ServerMuted && SettingsMenu.VoiceEnabled;
        if (!_speakers.TryGetValue(playerId, out var speaker))
            return false;
        if (IsMutedByMe(playerId, _accountProvider(playerId)))
            return false;

        return System.Environment.TickCount64 - speaker.LastFrameMs <= 300;
    }

    public void OnVoiceFrame(S2C_VoiceFrame frame)
    {
        var accountId = _accountProvider(frame.SpeakerId);

        if (IsMutedByMe(frame.SpeakerId, accountId))
            return;

        if (!_speakers.TryGetValue(frame.SpeakerId, out var speaker))
        {
            speaker = new Speaker
            {
                Id = frame.SpeakerId,
                Decoder = VoiceOpusDecoder.Create(),
                Jitter = new VoiceJitterBuffer(),
                Clip = CreateClip(frame.SpeakerId),
                LastFrameMs = System.Environment.TickCount64
            };
            _speakers[frame.SpeakerId] = speaker;
        }

        speaker.Jitter.Push(frame.Sequence, frame.Opus, System.Environment.TickCount64);
    }

    public void Pump()
    {
        var now = System.Environment.TickCount64;

        foreach (var id in _speakers.Keys.ToArray())
        {
            var speaker = _speakers[id];

            if (now - speaker.LastFrameMs > 2000)
            {
                speaker.Clip.Dispose();
                _speakers.Remove(id);

                continue;
            }

            while (speaker.Jitter.TryPop(now, out var pop))
            {
                var pcm = new short[VoiceProcessor.FrameSamples];

                try
                {
                    if (pop.IsPlc || pop.Opus is null)
                        speaker.Decoder.Decode(ReadOnlySpan<byte>.Empty, pcm.AsSpan(), VoiceProcessor.FrameSamples, true);
                    else
                        speaker.Decoder.Decode(pop.Opus.AsSpan(), pcm.AsSpan(), VoiceProcessor.FrameSamples, false);
                }
                catch (Exception)
                {
                    Array.Clear(pcm);
                }

                speaker.Clip.Submit(pcm);
                speaker.LastFrameMs = now;
            }

            speaker.Clip.Tick();
            var pos = _positionProvider(speaker.Id);
            var gain = (pos is { } p ? SpatialAudio.Gain(p) : 1f) * SettingsMenu.VoiceVolume;
            speaker.Clip.SetPosition(pos, gain);
        }
    }

    public void Dispose()
    {
        SettingsMenu.VoiceCaptureDevices = null;
        Processor.Dispose();
        foreach (var speaker in _speakers.Values)
            speaker.Clip.Dispose();
        _speakers.Clear();
    }

    internal static IVoiceClip CreateClip(Guid speakerId)
    {
#if WEB_AUDIO
        var voiceId = BitConverter.ToInt32(speakerId.ToByteArray(), 0);

        return new BrowserVoiceClip(voiceId);
#else

        return new DesktopVoiceClip();
#endif
    }
}
