# RZeroF1 Minecraft Projection SDK

[简体中文](README.md)

An independent .NET SDK for reading Minecraft projections, loading game resources, building models and meshes, slicing scenes, controlling cameras, rendering with Direct3D 11, capturing PNG images, and reporting resource diagnostics. Hosts use the public API and provide file selection, client discovery, and input events.

Campfires, brushable blocks, shelves and vaults share a static item model resolver on registered clients. Spawners and trial spawners can display pigs, sheep, slimes, spiders and cave spiders. The host can inspect block, item and entity contributions separately through `RenderDiagnostics`.

Reads Litematica `.litematic`, Sponge `.schem`, numeric MCEdit Alpha `.schematic` and individual Alpha flat-array `.dat` chunks. Historical inputs use the selected client's verified numeric ID, metadata and render type recipes. The managed assembly targets `net10.0`. The native renderer targets Windows x64.

Hosts can supply `ProjectionRenderOptions.WorldContext` for moving pistons, beacons, end portals, end gateways and conduits. With `EnableAnimation = true`, a session can seek to a game tick and update supported model parts and animated textures. The [API reference](docs/api.md#世界上下文与动画) describes runtime samples and coverage limits.

Litematic and Sponge v2/v3 retain block entity data internally. The SDK selects the source DataVersion and target resource profile independently. A completed base with missing text, items or effects remains visible and reports `Partial`. Unknown data, known empty content, resource failures and unsupported contributions have distinct states. See the [data and diagnostics contract](docs/api.md).

P2 adds shared part poses, logical UVs, a bounded sprite resolver and material roles. Applicable chest, shulker, bed, bell, book, pot and copper statue geometry was verified at 1.19.2, 26.2 and 26.3. Double128 chests were also verified at 1.14.4. Static previews use canonical poses. P4 adds ordered cutout and additive rendering for embedded layers such as shield patterns and spider eyes.

Missing ordinary block models use a black/magenta placeholder. `ProjectionSession.RenderDiagnostics` reports grouped reasons, states and source-coordinate samples. Intentionally invisible blocks, unsupported numeric recipes and moving carriers with unavailable inputs retain their source identity. With animation disabled, texture metadata selects the initial frame. Waterlogged fluid geometry, fluid simulation and advanced lighting remain limited. NuGet and symbols archives use an explicit public file list.

Vanilla panes with all four horizontal connections explicitly false are hidden by default to remove floating end caps in test scenes. Use `new ProjectionSession(new ProjectionRenderOptions { HideIsolatedGlassPanes = false })` to retain their source geometry. Connected panes, source blocks and material counts are unchanged.

## Installation and integration

Version: `0.1.1`.

```xml
<PackageReference Include="RZeroF1.Minecraft.Projection" Version="0.1.1" />
```

Create one `ProjectionSession` per viewport. Supply Minecraft client JAR paths, obtain the target's COM pointer through a thin host adapter, and pass physical pixel dimensions. Attach the renderer before loading a projection:

```csharp
using RZeroF1.Minecraft.Projection;

using var session = new ProjectionSession();
session.AttachRenderer(panelIUnknown, pixelWidth, pixelHeight);
await session.LoadAsync(
    projectionPath,
    clientJarPaths.Select(path => new ProjectionClientSource(path)),
    cancellationToken: cancellationToken);

await session.ApplySliceAsync(axis: 1, minimum: 5, maximum: 5, cancellationToken);
session.RenderFrame(ProjectionMovementInput.None);
byte[] screenshot = await session.CapturePngAsync(cancellationToken);
ProjectionMemorySnapshot diagnostics = session.CaptureDiagnostics();
```

The host supplies the paths, COM pointer, dimensions, and cancellation token used above. Run rendering operations on the target's owning UI thread. For continuous display, call `RenderFrame` from a host frame callback; the SDK does not create a refresh timer.

## Rendering outputs

| API | Host target | Use case |
| --- | --- | --- |
| `AttachRenderer` | `SwapChainPanel` | Display 3D content through a swap chain |
| `AttachSurfaceRenderer` | `VirtualSurfaceImageSource` bound to an `Image` or `ImageBrush` | Overlay XAML Acrylic on the rendered model |

The image-surface path shares the model, slice, camera, and D3D11 drawing pipeline. Each presentation copies the frame to the XAML surface on the GPU, without CPU readback or PNG encoding. Explicit screenshots still require readback and encoding. Acrylic appearance depends on system transparency settings and the actual XAML layering.

Call `ResizeRenderer` when the viewport size or DPI changes. On unload, stop frame callbacks and await pending operations before detaching the renderer, clearing the image binding, and disposing the session. See the [API documentation, in Chinese](docs/api.md) for call ordering, threading, and ownership contracts.

## Building and packaging

Use Windows x64, the .NET 10 SDK, and Visual Studio C++ Build Tools:

```powershell
dotnet build RZeroF1.Minecraft.Projection.slnx -c Release
dotnet pack src/RZeroF1.Minecraft.Projection/RZeroF1.Minecraft.Projection.csproj -c Release -r win-x64
```

Packages are written to `artifacts/packages/`. The native build uses ABI headers from a pinned `Microsoft.WindowsAppSDK.WinUI` package without adding a WinUI runtime dependency to the managed SDK assembly.

Local test and package consumer projects are not tracked in Git. CI builds and packs the SDK, validates the closed package payload, and checks SourceLink metadata. Resource regression, package consumer checks, and visual verification run separately on the local machine.

Compilation, automated tests, and visual inspection are separate checks. Native image-surface tests do not replace manual verification of WinUI rendering, Acrylic, or interaction.

## Documentation and licenses

The detailed documentation is in Chinese:

- [API and host integration](docs/api.md)
- [Architecture and resource ownership](docs/architecture.md)
- [NuGet package and version notes](docs/nuget.md)
- [Native renderer build instructions](native/projection/README.md)

Project code is licensed under the [Mozilla Public License 2.0](LICENSE). Third-party parser components retain their MIT licenses and source attributions in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and `licenses/`.
