using Hisa.App.Services;
using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class AlertSoundPlayerTests
{
    [Fact]
    public async Task CandidatesAdvanceOnFailuresAndStopOnSuccessWithTheirOwnVolumes()
    {
        XmppAlertSound[] candidates =
        [
            new("", 0.1),
            new("missing.wav", 0.2),
            new("broken.wav", 0.3),
            new("mention.wav", 0.4),
            new("direct.wav", 0.5)
        ];
        var attempts = new List<XmppAlertSound>();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playback = AlertSoundPlayer.PlayCandidatesAsync(candidates, async (sound, volume) =>
        {
            attempts.Add(new(sound, volume));
            if (sound == "broken.wav") throw new InvalidDataException("Invalid audio");
            if (sound == "mention.wav") return await pending.Task;
            return false;
        });
        Assert.False(playback.IsCompleted);
        Assert.Equal(candidates[1..4], attempts);
        pending.SetResult(true);
        Assert.True(await playback);
        Assert.Equal(candidates[1..4], attempts);
    }

    [Fact]
    public async Task ExhaustedCandidatesReportFailure()
    {
        var count = 0;
        Assert.False(await AlertSoundPlayer.PlayCandidatesAsync(
            [new("custom.wav", 0.2), new("fallback.wav", 0.3)], (_, _) =>
            {
                count++;
                return Task.FromResult(false);
            }));
        Assert.Equal(2, count);
        Assert.False(await AlertSoundPlayer.PlayCandidatesAsync([]));
    }

    [Fact]
    public async Task MissingFilesFallThroughWithoutPlayingAudio()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".wav");
        Assert.False(await AlertSoundPlayer.PlayCandidatesAsync([new(missing, 0.4)]));
    }
}
