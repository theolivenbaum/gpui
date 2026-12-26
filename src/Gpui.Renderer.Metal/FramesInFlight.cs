namespace Gpui.Renderer.Metal;

/// <summary>
/// Frames committed to the GPU and what each holds until it completes: its instance buffers and its atlas frame.
/// Rust returns these from the command buffer's completion handler; the port polls the command buffers' status at the
/// start of the next frame instead (no Objective-C block, nothing runs on Metal's thread), and waits for the oldest
/// frame when <see cref="MaxFramesInFlight"/> are pending (the layer has three drawables anyway).
/// </summary>
internal sealed class FramesInFlight(InstanceBufferPool pool, MetalAtlas atlas)
{
    /// <summary>As many frames as the layer has drawables (<c>maximumDrawableCount = 3</c>).</summary>
    public const int MaxFramesInFlight = 3;

    private readonly List<Frame> _frames = [];
    private readonly Stack<List<IInstanceBuffer>> _spareLists = new();

    private readonly record struct Frame(nint CommandBuffer, IInstanceBuffer Buffer, List<IInstanceBuffer> Filled, ulong AtlasFrame);

    public int Count => _frames.Count;

    /// <summary>A list for a frame's filled buffers (reused).</summary>
    public List<IInstanceBuffer> RentList() => _spareLists.TryPop(out List<IInstanceBuffer>? list) ? list : [];

    /// <summary>Tracks a committed frame; <paramref name="commandBuffer"/> must stay valid (retained) until it is retired.</summary>
    public void Add(nint commandBuffer, IInstanceBuffer buffer, List<IInstanceBuffer> filled, ulong atlasFrame) =>
        _frames.Add(new Frame(commandBuffer, buffer, filled, atlasFrame));

    /// <summary>
    /// Retires every frame <paramref name="isComplete"/> says the GPU finished (in any order: a frame that failed
    /// completes too), releasing its command buffer with <paramref name="release"/>.
    /// </summary>
    public void RetireCompleted(Func<nint, bool> isComplete, Action<nint> release)
    {
        for (int i = 0; i < _frames.Count;)
        {
            if (isComplete(_frames[i].CommandBuffer))
            {
                Retire(i, release);
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>Retires the oldest frame after <paramref name="wait"/> blocked until it completed.</summary>
    public void RetireOldest(Action<nint> wait, Action<nint> release)
    {
        if (_frames.Count > 0)
        {
            wait(_frames[0].CommandBuffer);
            Retire(0, release);
        }
    }

    private void Retire(int index, Action<nint> release)
    {
        Frame frame = _frames[index];
        _frames.RemoveAt(index);
        pool.Release(frame.Buffer);
        foreach (IInstanceBuffer filled in frame.Filled)
        {
            filled.Dispose();
        }
        frame.Filled.Clear();
        _spareLists.Push(frame.Filled);
        atlas.EndFrame(frame.AtlasFrame);
        release(frame.CommandBuffer);
    }
}
