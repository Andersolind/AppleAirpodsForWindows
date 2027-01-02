namespace WPods.Audio;

internal enum RecoveryStep
{
    None,

    /// <summary>A new decoder: enough when only its state was damaged.</summary>
    ResetDecoder,

    /// <summary>Stop the AirPods' mic stream and start it again.</summary>
    RestartStream,
}

/// <summary>
/// When to do what while the mic stream is static (<see cref="NoiseGuard"/>): a new decoder at once, then stream
/// restarts at growing intervals, so the AirPods are never flooded with commands. Times are in ms.
/// </summary>
internal sealed class NoiseRecovery
{
    // After the decoder reset, then between restarts; the last one repeats.
    private static readonly long[] Waits = [1500, 8000, 30_000, 60_000];

    private bool _active;
    private long _due;

    /// <summary>Stream restarts since the static started.</summary>
    public int Restarts { get; private set; }

    public void Reset() => _active = false;

    public RecoveryStep Next(bool noise, long now)
    {
        if (!noise)
        {
            _active = false;
            return RecoveryStep.None;
        }
        if (!_active)
        {
            _active = true;
            Restarts = 0;
            _due = now + Waits[0];
            return RecoveryStep.ResetDecoder;
        }
        if (now < _due)
        {
            return RecoveryStep.None;
        }
        Restarts++;
        _due = now + Waits[Math.Min(Restarts, Waits.Length - 1)];
        return RecoveryStep.RestartStream;
    }
}
