using System.Numerics;
using System.Runtime.InteropServices;
namespace RZeroF1.Minecraft.Projection;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct ProjectionBatchFrame(int BatchIndex, Matrix4x4 Transform, Vector2 UvOffset)
{
    internal Vector2 UvScale { get; init; } = Vector2.One;
}

internal sealed class ProjectionNativeRenderer : IDisposable
{
    private const int EndPortal = 5;
    private const int EndGateway = 6;
    private const int BeamGlow = 8;

    private nint _renderer;
    private uint _width;
    private uint _height;
    private bool _disposed;
    private readonly Dictionary<string, DecodedTexture> _decodedTextures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DecodedTexture> _sceneAnimations = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsCreated => _renderer != 0;

    internal uint FeatureLevel { get; private set; }

    internal ulong GpuBytesEstimate =>
        _renderer == 0 ? 0 : Native.Memory(_renderer);

    internal Task UploadAsync(
        ProjectionBakedScene scene,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_renderer == 0)
            return Task.CompletedTask;
        Check(Native.Clear(_renderer));
        ReleaseSceneTextures();
        return UploadBatchesAsync(scene, slice: false, cancellationToken);
    }

    internal Task UploadSliceAsync(
        ProjectionBakedScene scene,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_renderer == 0)
            return Task.CompletedTask;
        Check(Native.ClearSlice(_renderer));
        return UploadBatchesAsync(scene, slice: true, cancellationToken);
    }

    internal void ClearSlice()
    {
        if (_renderer != 0)
            Check(Native.ClearSlice(_renderer));
    }

    internal void SetClip(int axis, float minimum, float maximum)
    {
        if (_renderer != 0)
            Check(Native.Clip(_renderer, axis, minimum, maximum));
    }

    internal void SetCamera(Vector3 eye, Vector3 target)
    {
        if (_renderer != 0)
            Check(Native.Camera(_renderer, eye.X, eye.Y, eye.Z, target.X, target.Y, target.Z));
    }

    internal void Clear()
    {
        if (_renderer != 0)
        {
            Check(Native.Clear(_renderer));
            ReleaseSceneTextures();
        }
    }

    internal unsafe void ApplyFrame(
        ReadOnlySpan<ProjectionBatchFrame> frames,
        double ticks,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(ticks))
            throw new ArgumentOutOfRangeException(nameof(ticks));
        if (_renderer == 0)
            return;

        var cancelled = 0;
        using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.UnsafeRegister(static state => Interlocked.Exchange(ref *(int*)(nint)state!, 1), (nint)(&cancelled))
            : default;
        fixed (ProjectionBatchFrame* updates = frames)
        {
            var result = Native.ApplyFrame(_renderer, updates, (uint)frames.Length, ticks,
                cancellationToken.CanBeCanceled ? &cancelled : null);
            if (result == unchecked((int)0x800704C7))
                cancellationToken.ThrowIfCancellationRequested();
            Check(result);
        }
    }

    internal void Draw()
    {
        if (_renderer != 0)
            Check(Native.Draw(_renderer));
    }

    internal Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        if (_renderer == 0)
            throw new InvalidOperationException("D3D11 viewport has not been created.");
        cancellationToken.ThrowIfCancellationRequested();
        var pixels = new byte[checked((int)(_width * _height * 4))];
        Check(Native.Pixels(_renderer, pixels, (uint)pixels.Length));
        return Task.FromResult(ProjectionPng.EncodeBgra(pixels, checked((int)_width), checked((int)_height)));
    }

    internal void Attach(nint swapChainPanel, uint width, uint height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_renderer != 0)
            return;

        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        Check(Native.Create(swapChainPanel, _width, _height, out _renderer));
        FeatureLevel = Native.Feature(_renderer);
    }

    internal void Resize(uint width, uint height)
    {
        if (_renderer == 0)
            return;
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height)
            return;
        Check(Native.Resize(_renderer, width, height));
        _width = width;
        _height = height;
    }

    internal void Detach()
    {
        if (_renderer == 0)
            return;
        ReleaseSceneTextures();
        Native.Destroy(_renderer);
        _renderer = 0;
        FeatureLevel = 0;
        _width = 0;
        _height = 0;
    }

    private static void ReleaseTextures(Dictionary<string, DecodedTexture> textures)
    {
        foreach (var texture in textures.Values)
            Native.DestroyTexture(texture.Handle);
        textures.Clear();
    }

    private void ReleaseSceneTextures()
    {
        ReleaseDecodedTextureCache();
        ReleaseTextures(_sceneAnimations);
    }

    internal void ReleaseDecodedTextureCache() => ReleaseTextures(_decodedTextures);

    private Task UploadBatchesAsync(
        ProjectionBakedScene scene,
        bool slice,
        CancellationToken cancellationToken)
    {
        var textures = slice ? new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase) : _decodedTextures;
        var animations = slice ? new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase) : _sceneAnimations;
        try
        {
            foreach (var batch in scene.Batches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var isPortal = batch.Mode is EndPortal or EndGateway;
                var effect = batch.Mode is >= EndPortal and <= BeamGlow;
                var texture = isPortal
                    ? GetTexture(scene, textures, batch.TextureId, requirePng: true)
                    : GetBatchTexture(scene, textures, animations, batch.TextureId, effect);
                var secondary = isPortal
                    ? GetTexture(scene, textures, batch.SecondaryTextureId
                        ?? throw new InvalidDataException("An end portal batch requires a secondary texture."), requirePng: true).Handle
                    : 0;
                var isDynamic = !slice && batch.Motion is not null;
                var mode = batch.Mode == 0 && texture.HasTransparency ? 1 : batch.Mode;
                unsafe
                {
                    fixed (ProjectionMeshVertex* vertices = batch.Vertices)
                    fixed (uint* indices = batch.Indices)
                    {
                        var vertexCount = (uint)batch.Vertices.Length;
                        var indexCount = (uint)batch.Indices.Length;
                        var sliceFlag = slice ? 1 : 0;
                        Check(effect || isDynamic
                            ? Native.MeshEx(_renderer, vertices, vertexCount, indices, indexCount,
                                texture.Handle, secondary, mode, sliceFlag, isDynamic ? 1 : 0)
                            : Native.Mesh(_renderer, vertices, vertexCount, indices, indexCount,
                                texture.Handle, mode, sliceFlag));
                    }
                }
            }
            return Task.CompletedTask;
        }
        finally
        {
            if (slice)
            {
                ReleaseTextures(textures);
                ReleaseTextures(animations);
            }
        }
    }

    private DecodedTexture GetBatchTexture(
        ProjectionBakedScene scene,
        Dictionary<string, DecodedTexture> textures,
        Dictionary<string, DecodedTexture> animations,
        string textureId,
        bool requirePng)
    {
        if (animations.TryGetValue(textureId, out var texture) ||
            (animations != _sceneAnimations && _sceneAnimations.TryGetValue(textureId, out texture)))
            return texture;
        if (!scene.MaterialAnimations.TryGetValue(textureId, out var animation))
            return GetTexture(scene, textures, textureId, requirePng);
        texture = Native.DecodeAnimation(_renderer, animation);
        animations.Add(textureId, texture);
        return texture;
    }

    private DecodedTexture GetTexture(ProjectionBakedScene scene, Dictionary<string, DecodedTexture> textures,
        string textureId, bool requirePng)
    {
        if (!textures.TryGetValue(textureId, out var texture) &&
            (textures == _decodedTextures || !_decodedTextures.TryGetValue(textureId, out texture)))
        {
            scene.TexturePng.TryGetValue(textureId, out var png);
            texture = Native.DecodeTexture(_renderer, png, requirePng);
            textures.Add(textureId, texture);
        }
        if (requirePng && texture.IsFallback)
            throw new InvalidDataException($"An effect batch requires a valid PNG for '{textureId}'.");
        return texture;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Detach();
    }

    private static void Check(int result)
    {
        if (result < 0)
            Marshal.ThrowExceptionForHR(result);
    }

    private static class Native
    {
        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_texture_create",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int CreateTexture(nint renderer, byte[]? png, uint size, out nint texture, out int hasTransparency);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_texture_destroy",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern void DestroyTexture(nint texture);

        public static DecodedTexture DecodeTexture(nint renderer, byte[]? png, bool requirePng)
        {
            if (requirePng && png is null)
                throw new InvalidDataException("An effect batch texture is missing.");
            var isFallback = png is null;
            png ??= ProjectionTextureLoader.MissingPng;
            var result = CreateTexture(renderer, png, (uint)png.Length, out var texture, out var hasTransparency);
            if (!requirePng && (result == unchecked((int)0x80070057) ||
                (result & unchecked((int)0xffffff00)) == unchecked((int)0x88982f00)))
            {
                isFallback = true;
                var fallback = ProjectionTextureLoader.MissingPng;
                result = CreateTexture(renderer, fallback, (uint)fallback.Length, out texture, out hasTransparency);
            }
            Check(result);
            return new DecodedTexture(texture, hasTransparency != 0, isFallback);
        }

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_texture_create_animation",
            CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe int CreateAnimation(
            nint renderer, byte[] png, uint pngSize, uint frameWidth, uint frameHeight,
            TextureFrame* frames, uint frameCount, int interpolation, out nint texture, out int hasTransparency);

        public static unsafe DecodedTexture DecodeAnimation(nint renderer, ProjectionTextureAnimation animation)
        {
            IReadOnlyList<ProjectionTextureFrame> timeline = animation.Frames;
            var frames = new TextureFrame[timeline.Count];
            for (var index = 0; index < frames.Length; index++)
            {
                var frame = timeline[index];
                frames[index] = new TextureFrame(frame.Index, frame.DurationTicks);
            }
            var png = animation.AtlasPng;
            var interpolation = animation.Interpolation == ProjectionTextureInterpolation.Unknown
                ? ProjectionTextureInterpolation.Discrete : animation.Interpolation;
            fixed (TextureFrame* entries = frames)
            {
                Check(CreateAnimation(renderer, png, (uint)png.Length, checked((uint)animation.FrameWidth),
                    checked((uint)animation.FrameHeight), entries, (uint)frames.Length, (int)interpolation,
                    out var texture, out var hasTransparency));
                return new DecodedTexture(texture, hasTransparency != 0, IsFallback: false);
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private readonly record struct TextureFrame(int Index, int DurationTicks);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_create",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Create(nint panel, uint width, uint height, out nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_destroy",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern void Destroy(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_resize",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Resize(nint renderer, uint width, uint height);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_clear",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Clear(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_clear_slice",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int ClearSlice(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_clip",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Clip(nint renderer, int axis, float minimum, float maximum);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_mesh",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern unsafe int Mesh(
            nint renderer,
            ProjectionMeshVertex* vertices,
            uint vertexCount,
            uint* indices,
            uint indexCount,
            nint texture,
            int mode,
            int slice);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_mesh_ex",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern unsafe int MeshEx(
            nint renderer,
            ProjectionMeshVertex* vertices,
            uint vertexCount,
            uint* indices,
            uint indexCount,
            nint texture,
            nint secondaryTexture,
            int mode,
            int slice,
            int isDynamic);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_apply_frame_ex",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern unsafe int ApplyFrame(
            nint renderer, ProjectionBatchFrame* frames, uint frameCount, double ticks, int* cancelled);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_camera",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Camera(
            nint renderer,
            float x, float y, float z,
            float targetX, float targetY, float targetZ);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_draw",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Draw(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_feature",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern uint Feature(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_memory",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern ulong Memory(nint renderer);

        [DllImport("rzero_projection_d3d11", EntryPoint = "renderer_pixels",
            CallingConvention = CallingConvention.Cdecl)]
        public static extern int Pixels(nint renderer, [Out] byte[] pixels, uint size);
    }

    private readonly record struct DecodedTexture(nint Handle, bool HasTransparency, bool IsFallback);
}
