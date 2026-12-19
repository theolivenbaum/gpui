namespace Gpui;

public sealed partial class App
{
    private bool _reduceMotion;

    /// <summary>When the app started: <see cref="Animation.RepeatSynced"/> animations take their phase from it.</summary>
    internal TimeSpan SyncedAnimationEpoch { get; }

    /// <summary>
    /// Whether animations render statically (Rust's <c>reduce_motion</c>): oneshot animations at their
    /// end, repeating ones at their start, springs at their target, and no animation frames are scheduled.
    /// </summary>
    public bool ReduceMotion => _reduceMotion;

    /// <summary>Turns reduced motion on or off and redraws every window.</summary>
    public void SetReduceMotion(bool reduceMotion)
    {
        if (_reduceMotion != reduceMotion)
        {
            _reduceMotion = reduceMotion;
            RefreshCore();
        }
    }
}
