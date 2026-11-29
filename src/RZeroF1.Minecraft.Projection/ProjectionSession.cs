using System.Diagnostics;
using System.Numerics;

namespace RZeroF1.Minecraft.Projection;

public sealed record ProjectionMemorySnapshot(
    long PrivateBytes,
    long WorkingSet,
    long ManagedBytes,
    long DocumentBytes,
    long MeshBytes,
    ulong GpuBytes,
    long ResourceBytes,
    long CachedSliceBytes);

public sealed record ClientResourceInfo(
    string Path,
    string Label,
    int? DataVersion,
    string DataVersionLabel,
    string Sha256);

[Flags]
public enum ProjectionMovementInput
{
    None = 0,
    Forward = 1,
    Backward = 2,
    Right = 4,
    Left = 8,
    Up = 16,
    Down = 32,
    Fast = 64,
    Precise = 128
}

public sealed partial class ProjectionSession : IDisposable
{
    private readonly ProjectionRenderOptions _renderOptions = new();

    public ProjectionSession()
    {
    }

    public ProjectionSession(ProjectionRenderOptions renderOptions)
    {
        ArgumentNullException.ThrowIfNull(renderOptions);
        _renderOptions = renderOptions;
    }

    private const long MaxSliceCacheBytes = 128L * 1024 * 1024;
    private readonly Dictionary<SliceBoundaryKey, ProjectionBakedScene> _sliceCache = [];
    private readonly SemaphoreSlim _clientDiscoveryGate = new(1, 1);
    private readonly ProjectionNativeRenderer _renderer = new();
    private ClientSourceStamp[]? _clientSourceStamps;
    private IReadOnlyList<ProjectionClientResource> _discoveredClients = [];
    private ProjectionResourceSet? _resources;
    private int _disposed;
    private int _cachedSliceAxis = -1;
    private int _cachedSliceMinimum;
    private int _cachedSliceMaximum;
    private long _lastFrameTimestamp;
    private (int Axis, float Min, float Max) _clip = (-1, 0, 0);
    private ProjectionBakedScene? _activeBoundary;

    public ProjectionDocument? Document { get; private set; }
    internal ProjectionBakedScene? Scene { get; private set; }
    internal ProjectionSliceIndex? SliceIndex { get; private set; }
    public ClientResourceInfo? SelectedClient { get; private set; }
    public string? SourcePath => Document?.SourcePath;
    public ProjectionCamera Camera { get; } = new();
    public bool IsRendererCreated => _renderer.IsCreated;
    internal uint FeatureLevel => _renderer.FeatureLevel;
    internal ulong GpuBytesEstimate => _renderer.GpuBytesEstimate;
    public long CachedSliceBytes { get; private set; }
    internal IReadOnlyList<ProjectionMaterialGroup> FullMaterialGroups { get; private set; } = [];
    internal IReadOnlyList<ProjectionMaterialGroup> SliceMaterialGroups { get; private set; } = [];
    public IReadOnlyDictionary<string, byte[]> MaterialIcons { get; private set; } =
        new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<ProjectionRenderDiagnostic> RenderDiagnostics => Scene?.Diagnostics ?? [];
    public IReadOnlyList<string> Warnings =>
        (Document?.Warnings ?? []).Concat(Scene?.Warnings ?? []).Concat(_resources?.Warnings ?? [])
            .Distinct(StringComparer.Ordinal).Take(500).ToArray();

    internal ProjectionResourceSet? Resources => _resources;

    public void AttachRenderer(nint swapChainPanel, uint width, uint height)
    {
        ThrowIfDisposed();
        if (_renderer.IsCreated) return;
        _renderer.Attach(swapChainPanel, width, height);
        try
        {
            if (Scene is not null) RestoreScene();
        }
        catch
        {
            _renderer.Detach();
            throw;
        }
    }

    public void ResizeRenderer(uint width, uint height) => _renderer.Resize(width, height);

    /// <summary>
    /// 通过 COM 标识连接不透明的 WinUI VirtualSurfaceImageSource。
    /// 在 XAML UI 线程调用，图像源需保留至 DetachRenderer。
    /// ResizeRenderer 同时调整图像源和 GPU 目标尺寸；RenderFrame
    /// 绘制时刷新完整表面，供 XAML 亚克力采样 3D 画面。
    /// </summary>
    public void AttachSurfaceRenderer(nint surfaceImageSource, uint width, uint height)
    {
        AttachRenderer(surfaceImageSource, width, height);
    }

    public void DetachRenderer() => _renderer.Detach();

    public Task<byte[]> CapturePngAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_renderer.IsCreated) RefreshAnimation(Stopwatch.GetTimestamp());
        return _renderer.CapturePngAsync(cancellationToken);
    }

    private void RestoreScene()
    {
        _renderer.UploadAsync(Scene!).GetAwaiter().GetResult();
        if (_activeBoundary is not null)
            _renderer.UploadSliceAsync(_activeBoundary).GetAwaiter().GetResult();
        _renderer.SetClip(_clip.Axis, _clip.Min, _clip.Max);
        UpdateCamera();
        _player?.Apply(_renderer, AnimationTime, ViewDirection(), _animationInputs, default, force: true, sceneEye: Camera.SceneEye);
    }

    public async Task LoadAsync(
        string projectionPath,
        IEnumerable<ProjectionClientSource> clients,
        string? resourcePackPath = null,
        IProgress<ProjectionLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(projectionPath);
        ArgumentNullException.ThrowIfNull(clients);
        Clear();
        var document = await Task.Run(
            () => ProjectionReader.ReadAsync(
                projectionPath,
                progress: progress,
                cancellationToken: cancellationToken),
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = await DiscoverClientResourcesAsync(clients, cancellationToken);
        var client = ChooseClient(candidates, document.DataVersion)
            ?? throw new InvalidOperationException("No readable Minecraft client JAR was supplied.");
        var resources = new ProjectionResourceSet(client.Path);
        try
        {
            if (!string.IsNullOrWhiteSpace(resourcePackPath))
                resources.AddResourcePack(resourcePackPath);
            var index = await Task.Run(() => new ProjectionSliceIndex(document), cancellationToken);
            var scene = await Task.Run(
                () => new ProjectionModelBaker(resources, _renderOptions).Build(document, progress, cancellationToken),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_renderer.IsCreated)
            {
                await _renderer.UploadAsync(scene, cancellationToken);
                _renderer.SetClip(-1, 0, 0);
            }
            Camera.Initialize(document);
            var player = CreatePlayer(scene, cancellationToken);
            _resources = resources;
            resources = null!;
            SelectedClient = ToClientResourceInfo(client);
            Document = document;
            SliceIndex = index;
            Scene = scene;
            _player = player;
            FullMaterialGroups = index.GroupMaterials();
            SliceMaterialGroups = [];
            MaterialIcons = BuildMaterialIcons(scene);
            UpdateCamera();
            progress?.Report(new ProjectionLoadProgress("complete", document.Blocks.Count, document.Blocks.Count, "投影与网格载入完成"));
        }
        catch
        {
            Clear();
            throw;
        }
        finally
        {
            resources?.Dispose();
        }
    }

    public async Task<IReadOnlyList<ClientResourceInfo>> DiscoverClientsAsync(
        IEnumerable<ProjectionClientSource> clients,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ThrowIfDisposed();
        var resources = await DiscoverClientResourcesAsync(clients, cancellationToken);
        return resources
            .Select(static item => new ClientResourceInfo(item.Path, item.Label, item.DataVersion, item.DataVersionLabel, item.Sha256))
            .ToArray();
    }

    public async Task ApplyResourcePackAsync(
        string path,
        IProgress<ProjectionLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var document = Document ?? throw new InvalidOperationException("No projection is loaded.");
        var current = _resources ?? throw new InvalidOperationException("Minecraft resources are not loaded.");
        var replacement = new ProjectionResourceSet(current.ClientJarPath);
        var replacingGpu = false;
        try
        {
            replacement.AddResourcePack(path);
            var scene = await Task.Run(
                () => new ProjectionModelBaker(replacement, _renderOptions).Build(document, progress, cancellationToken),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var icons = BuildMaterialIcons(scene);
            if (_renderer.IsCreated)
            {
                replacingGpu = true;
                await _renderer.UploadAsync(scene, cancellationToken);
                _renderer.SetClip(-1, 0, 0);
            }
            var player = CreatePlayer(scene, cancellationToken);
            _resources = replacement;
            replacement = null!;
            _sliceCache.Clear();
            CachedSliceBytes = 0;
            Scene = scene;
            _player = player;
            SliceMaterialGroups = [];
            MaterialIcons = icons;
            _cachedSliceAxis = -1;
            _clip = (-1, 0, 0);
            _activeBoundary = null;
        }
        catch
        {
            if (replacingGpu)
            {
                try { RestoreScene(); }
                catch { _renderer.Detach(); }
            }
            throw;
        }
        finally
        {
            replacement?.Dispose();
        }
        current.Dispose();
    }

    public async Task ReloadAsync(
        IProgress<ProjectionLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var document = Document ?? throw new InvalidOperationException("No projection is loaded.");
        var client = SelectedClient ?? throw new InvalidOperationException("No Minecraft client is selected.");
        await LoadAsync(
            document.SourcePath,
            [new ProjectionClientSource(client.Path, client.Label)],
            progress: progress,
            cancellationToken: cancellationToken);
    }

    public int VisibleBlockCount(int axis = -1, int minimum = int.MinValue, int maximum = int.MaxValue) =>
        SliceIndex?.VisibleBlockCount(axis, minimum, maximum) ?? 0;

    public IReadOnlyList<ProjectionMaterialGroup> GetMaterialGroups(
        int axis = -1,
        int minimum = int.MinValue,
        int maximum = int.MaxValue)
    {
        if (SliceIndex is null)
            return [];
        if (axis < 0)
            return FullMaterialGroups;
        if (axis == _cachedSliceAxis && minimum == _cachedSliceMinimum && maximum == _cachedSliceMaximum)
            return SliceMaterialGroups;
        _cachedSliceAxis = axis;
        _cachedSliceMinimum = minimum;
        _cachedSliceMaximum = maximum;
        return SliceMaterialGroups = SliceIndex.GroupMaterials(axis, minimum, maximum);
    }

    public string GetDisplayName(string blockName) =>
        _resources?.GetDisplayName(blockName) ?? blockName;

    public async Task ApplySliceAsync(
        int axis,
        int minimum,
        int maximum,
        CancellationToken cancellationToken = default,
        bool rebuildBoundary = true)
    {
        ThrowIfDisposed();
        if (Document is null || Scene is null || _resources is null)
            return;
        cancellationToken.ThrowIfCancellationRequested();
        if (axis < 0)
        {
            if (_renderer.IsCreated)
            {
                _renderer.ClearSlice();
                _renderer.SetClip(-1, 0, 0);
            }
            _clip = (-1, 0, 0);
            _activeBoundary = null;
            return;
        }
        if (axis > 2)
            throw new ArgumentOutOfRangeException(nameof(axis));

        var center = Document.CenterOnAxis(axis);
        var nextClip = (Axis: axis, Min: (float)(minimum - center), Max: (float)(maximum + 1d - center));
        if (!rebuildBoundary)
        {
            _renderer.SetClip(nextClip.Axis, nextClip.Min, nextClip.Max);
            _clip = nextClip;
            return;
        }

        var key = new SliceBoundaryKey(axis, minimum, maximum);
        if (!_sliceCache.TryGetValue(key, out var boundary))
        {
            var document = Document;
            var index = SliceIndex!;
            var resources = _resources;
            boundary = await Task.Run(
                () => new ProjectionModelBaker(resources, _renderOptions).BuildSliceBoundary(
                    document, index, axis, minimum, maximum, cancellationToken),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = boundary.EstimatedCpuBytes;
            if (bytes <= MaxSliceCacheBytes)
            {
                while (_sliceCache.Count > 0 && CachedSliceBytes + bytes > MaxSliceCacheBytes)
                {
                    var oldest = _sliceCache.First();
                    CachedSliceBytes -= oldest.Value.EstimatedCpuBytes;
                    _sliceCache.Remove(oldest.Key);
                }
                _sliceCache[key] = boundary;
                CachedSliceBytes += bytes;
            }
        }
        if (_renderer.IsCreated)
        {
            try
            {
                await _renderer.UploadSliceAsync(boundary, cancellationToken);
                _renderer.SetClip(nextClip.Axis, nextClip.Min, nextClip.Max);
            }
            catch
            {
                try
                {
                    if (_activeBoundary is null) _renderer.ClearSlice();
                    else await _renderer.UploadSliceAsync(_activeBoundary);
                    _renderer.SetClip(_clip.Axis, _clip.Min, _clip.Max);
                }
                catch { _renderer.Detach(); }
                throw;
            }
        }
        _activeBoundary = boundary;
        _clip = nextClip;
    }

    public ProjectionMemorySnapshot CaptureDiagnostics()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new ProjectionMemorySnapshot(
            process.PrivateMemorySize64,
            process.WorkingSet64,
            GC.GetTotalMemory(false),
            Document?.EstimatedCpuBytes ?? 0,
            (Scene?.EstimatedCpuBytes ?? 0) + (_player?.EstimatedCpuBytes ?? 0),
            GpuBytesEstimate,
            _resources?.CachedBytes ?? 0,
            CachedSliceBytes + (_activeBoundary is not null && !_sliceCache.ContainsValue(_activeBoundary)
                ? _activeBoundary.EstimatedCpuBytes : 0));
    }

    public void Clear()
    {
        if (_disposed != 0)
            return;
        if (_renderer.IsCreated)
            _renderer.Clear();
        ClearOwnedScene();
    }

    public void UpdateCamera() => _renderer.SetCamera(Camera.SceneEye, Camera.SceneTarget);

    public void RotateCamera(float deltaX, float deltaY)
    {
        Camera.Rotate(deltaX, deltaY);
        UpdateCamera();
    }

    public void PanCamera(float deltaX, float deltaY, float viewportHeight)
    {
        Camera.Pan(deltaX, deltaY, viewportHeight);
        UpdateCamera();
    }

    public void ZoomCamera(float wheelNotches)
    {
        Camera.Zoom(wheelNotches);
        UpdateCamera();
    }

    public void ResetCamera()
    {
        var document = Document ?? throw new InvalidOperationException("No projection is loaded.");
        Camera.Reset(document);
        UpdateCamera();
    }

    public void FocusCamera()
    {
        Camera.Focus();
        UpdateCamera();
    }

    public void SetCameraMode(ProjectionCameraMode mode)
    {
        Camera.SetMode(mode);
        UpdateCamera();
    }

    public bool RenderFrame(
        ProjectionMovementInput input = ProjectionMovementInput.None,
        float speedScale = 1,
        bool rendererBusy = false)
    {
        ThrowIfDisposed();
        if (!_renderer.IsCreated)
            return false;
        var now = Stopwatch.GetTimestamp();
        var elapsed = _lastFrameTimestamp == 0
            ? 1d / 60d
            : Math.Clamp((now - _lastFrameTimestamp) / (double)Stopwatch.Frequency, .001d, .05d);
        _lastFrameTimestamp = now;
        if (Camera.Mode == ProjectionCameraMode.Free)
        {
            var movement = Vector3.Zero;
            if (input.HasFlag(ProjectionMovementInput.Forward)) movement += Camera.FreeForward;
            if (input.HasFlag(ProjectionMovementInput.Backward)) movement -= Camera.FreeForward;
            if (input.HasFlag(ProjectionMovementInput.Right)) movement += Camera.FreeRight;
            if (input.HasFlag(ProjectionMovementInput.Left)) movement -= Camera.FreeRight;
            if (input.HasFlag(ProjectionMovementInput.Up)) movement += Vector3.UnitY;
            if (input.HasFlag(ProjectionMovementInput.Down)) movement -= Vector3.UnitY;
            Camera.MoveFree(
                movement,
                (float)elapsed,
                speedScale,
                input.HasFlag(ProjectionMovementInput.Fast),
                input.HasFlag(ProjectionMovementInput.Precise));
            UpdateCamera();
        }
        if (rendererBusy)
            return false;
        RefreshAnimation(now);
        _renderer.Draw();
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _renderer.Dispose();
        ClearOwnedScene();
    }

    private void ClearOwnedScene()
    {
        _resources?.Dispose();
        _resources = null;
        Document = null;
        Scene = null;
        SliceIndex = null;
        SelectedClient = null;
        FullMaterialGroups = [];
        SliceMaterialGroups = [];
        MaterialIcons = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        _sliceCache.Clear();
        CachedSliceBytes = 0;
        _cachedSliceAxis = -1;
        _lastFrameTimestamp = 0;
        _activeBoundary = null;
        _clip = (-1, 0, 0);
        _player = null;
        _animationInputs = null;
        _animationTimestamp = 0;
        _animationAnchor = 0;
        AnimationTime = 0;
        _sampledDirection = default;
    }

    private static IReadOnlyDictionary<string, byte[]> BuildMaterialIcons(ProjectionBakedScene scene)
    {
        var icons = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (stateKey, textureId) in scene.MaterialTextureIds)
        {
            if (scene.TexturePng.TryGetValue(textureId, out var png) && png is { Length: > 0 })
                icons.TryAdd(stateKey, png);
        }
        return icons;
    }

    private static ProjectionClientResource? ChooseClient(
        IReadOnlyList<ProjectionClientResource> clients,
        int? dataVersion)
    {
        if (dataVersion is int value)
        {
            var exact = clients.FirstOrDefault(client => client.DataVersion == value);
            if (exact is not null)
                return exact;
        }
        return clients.FirstOrDefault();
    }

    private static ClientResourceInfo ToClientResourceInfo(ProjectionClientResource client) =>
        new(client.Path, client.Label, client.DataVersion, client.DataVersionLabel, client.Sha256);

    private async Task<IReadOnlyList<ProjectionClientResource>> DiscoverClientResourcesAsync(
        IEnumerable<ProjectionClientSource> sources,
        CancellationToken cancellationToken)
    {
        var clientSources = sources.ToArray();
        var stamps = clientSources.Select(ClientSourceStamp.Create).ToArray();
        await _clientDiscoveryGate.WaitAsync(cancellationToken);
        try
        {
            if (_clientSourceStamps is not null && _clientSourceStamps.SequenceEqual(stamps))
                return _discoveredClients;

            var discovered = await Task.Run(
                () => ProjectionResourceDiscovery.ReadCandidatesAsync(clientSources, cancellationToken),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _clientSourceStamps = stamps;
            _discoveredClients = discovered;
            return _discoveredClients;
        }
        finally
        {
            _clientDiscoveryGate.Release();
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    private readonly record struct ClientSourceStamp(
        string Path,
        string? Label,
        long Length,
        long LastWriteTimeUtcTicks)
    {
        public static ClientSourceStamp Create(ProjectionClientSource source)
        {
            try
            {
                var path = System.IO.Path.GetFullPath(source.Path);
                var file = new FileInfo(path);
                return new ClientSourceStamp(
                    path,
                    source.Label,
                    file.Exists ? file.Length : -1,
                    file.Exists ? file.LastWriteTimeUtc.Ticks : 0);
            }
            catch (Exception exception) when (
                exception is ArgumentException or
                IOException or
                UnauthorizedAccessException or
                NotSupportedException or
                System.Security.SecurityException)
            {
                return new ClientSourceStamp(source.Path, source.Label, -1, 0);
            }
        }
    }

    private readonly record struct SliceBoundaryKey(int Axis, int Minimum, int Maximum);
}
