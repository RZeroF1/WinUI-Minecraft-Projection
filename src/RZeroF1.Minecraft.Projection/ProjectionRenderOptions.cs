namespace RZeroF1.Minecraft.Projection;

/// <summary>Immutable display policy for a projection session. Source blocks and material counts are retained.</summary>
public sealed record ProjectionRenderOptions
{
    /// <summary>Builds animation tracks for supported models. Playback starts paused at tick zero.</summary>
    public bool EnableAnimation { get; init; }

    /// <summary>
    /// Hides vanilla glass panes whose north/east/south/west connections are all explicitly false.
    /// This preview filter also hides intentionally placed unconnected panes; default is true.
    /// Set false to retain their source geometry.
    /// </summary>
    public bool HideIsolatedGlassPanes { get; init; } = true;

    /// <summary>Optional immutable dimension and world data outside the decoded projection regions.</summary>
    public IProjectionWorldContext? WorldContext { get; init; }
}
