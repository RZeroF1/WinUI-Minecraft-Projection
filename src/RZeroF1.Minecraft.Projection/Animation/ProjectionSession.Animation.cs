using System.Diagnostics;
using System.Numerics;

namespace RZeroF1.Minecraft.Projection;

public sealed partial class ProjectionSession
{
    private ProjectionScenePlayer? _player;
    private ProjectionAnimationInputs? _animationInputs;
    private double _animationAnchor;
    private long _animationTimestamp;
    private Vector3 _sampledDirection;
    private Vector3 _sampledEye;

    /// <summary>The most recently applied frame in game ticks, including its fractional tick.</summary>
    public double AnimationTime { get; private set; }

    public bool IsAnimationPlaying => _animationTimestamp != 0;

    public void SetAnimationTime(double ticks, CancellationToken cancellationToken = default)
    {
        RequireAnimation();
        if (!double.IsFinite(ticks) || ticks < 0 || ticks > (1L << 52))
            throw new ArgumentOutOfRangeException(nameof(ticks));
        ApplySample(ticks, _animationInputs, cancellationToken);
        _animationAnchor = ticks;
        if (IsAnimationPlaying) _animationTimestamp = Stopwatch.GetTimestamp();
    }

    public void SetAnimationInputs(ProjectionAnimationInputs? inputs, CancellationToken cancellationToken = default)
    {
        RequireAnimation();
        ApplySample(AnimationTime, inputs, cancellationToken);
        _animationInputs = inputs;
    }

    public void ResumeAnimation()
    {
        RequireAnimation();
        if (IsAnimationPlaying) return;
        _animationAnchor = AnimationTime;
        _animationTimestamp = Stopwatch.GetTimestamp();
    }

    public void PauseAnimation()
    {
        RequireAnimation();
        if (!IsAnimationPlaying) return;
        RefreshAnimation(Stopwatch.GetTimestamp());
        _animationTimestamp = 0;
    }

    public void ResetAnimation(CancellationToken cancellationToken = default)
    {
        SetAnimationTime(0, cancellationToken);
        _animationTimestamp = 0;
    }

    private void RequireAnimation()
    {
        ThrowIfDisposed();
        if (!_renderOptions.EnableAnimation || _player is null)
            throw new InvalidOperationException("Load a scene with EnableAnimation before sampling its animation.");
    }

    private ProjectionScenePlayer? CreatePlayer(ProjectionBakedScene scene, CancellationToken cancellationToken)
    {
        if (!_renderOptions.EnableAnimation && !scene.Batches.Any(batch => batch.IsDynamic)) return null;
        var player = new ProjectionScenePlayer(scene);
        var direction = ViewDirection();
        player.Apply(_renderer, AnimationTime, direction, _animationInputs, cancellationToken, sceneEye: Camera.SceneEye);
        _sampledDirection = direction;
        _sampledEye = Camera.SceneEye;
        return player;
    }

    private Vector3 ViewDirection()
    {
        var direction = Camera.SceneTarget - Camera.SceneEye;
        return direction.LengthSquared() > 1e-10f ? Vector3.Normalize(direction) : Vector3.UnitZ;
    }

    private void RefreshAnimation(long now)
    {
        if (_player is null) return;
        var ticks = IsAnimationPlaying
            ? Math.Min(1L << 52, _animationAnchor + Stopwatch.GetElapsedTime(_animationTimestamp, now).TotalSeconds * 20)
            : AnimationTime;
        if (ticks != AnimationTime || _sampledDirection != ViewDirection() || _sampledEye != Camera.SceneEye)
            ApplySample(ticks, _animationInputs, default);
    }

    private void ApplySample(double ticks, ProjectionAnimationInputs? inputs, CancellationToken cancellationToken)
    {
        var direction = ViewDirection();
        _player!.Apply(_renderer, ticks, direction, inputs, cancellationToken, sceneEye: Camera.SceneEye);
        AnimationTime = ticks;
        _sampledDirection = direction;
        _sampledEye = Camera.SceneEye;
    }
}
