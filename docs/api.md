# API 与宿主接入

## 世界上下文与动画

`ProjectionRenderOptions.WorldContext` 接受 `IProjectionWorldContext` 的只读快照。坐标使用投影文档的方块坐标，宿主负责映射到实际世界。`DimensionId` 和包含两端的 `WorldBounds` 可分别缺省。`GetBlock` 可以返回 `ProjectionWorldBlock.Unknown`、`Air` 或 `FromState(state)`。已知投影内容优先，区域之间留白或越界查询可由宿主补充。从加载开始到清理或替换该文档，快照应保持稳定并允许后台烘焙线程读取。切片和切包会复用同一快照。

`IProjectionWorldEffectsContext` 可进一步提供折跃门年龄、冷却、潮涌核心活动状态等观测。活塞依赖承载方块的移动状态与方向，可由 `GetMovingPistonProgress` 提供当前进度。信标需要有效底座和可判定的光柱路径。`RenderDiagnostics` 可区分缺少世界数据、资源加载失败与部分可见。

```csharp
using var session = new ProjectionSession(new ProjectionRenderOptions
{
    WorldContext = worldSnapshot,
    EnableAnimation = true
});
session.AttachSurfaceRenderer(surfaceIUnknown, pixelWidth, pixelHeight);
await session.LoadAsync(projectionPath, clients, cancellationToken: cancellationToken);
var samples = new Dictionary<ProjectionPosition, ProjectionBlockAnimationInput>
{
    [chestPosition] = new(Chest: new(PreviousOpenness: 0, Openness: 1))
};
session.SetAnimationInputs(new ProjectionAnimationInputs(samples), cancellationToken);
session.SetAnimationTime(0.5, cancellationToken);
var halfOpen = await session.CapturePngAsync(cancellationToken);
session.ResumeAnimation();
```

时间单位为游戏 tick，实时播放按每秒 20 tick 推进。`AnimationTime` 是最近应用的帧时间，`IsAnimationPlaying` 表示时钟是否运行。`SetAnimationTime` 接受 0 至 2⁵² 的有限数值，支持小数与反向跳时。`PauseAnimation()` 采样并暂停。`ResetAnimation()` 暂停在 tick 0，保留当前输入。`SetAnimationInputs(null)` 清除宿主提供的部件样本。首次加载及重新加载文档会清空输入并暂停在 0。应用资源包保留时钟和输入并重建该代际的模板。所有帧操作、截图及资源变更应由所属线程串行执行。在未启用动画或没有文档的 session 上操作动画会抛出 `InvalidOperationException`。无效时间会抛出 `ArgumentOutOfRangeException`。

箱盖、附魔台书本和刷怪笼旋转可以使用相邻原版 tick 的采样值。宿主在切换相邻采样时调用 `SetAnimationInputs`。钟使用敲击方向和敲击时刻，旗面使用实际世界坐标和对应的世界时间。文档身处的世界位置、玩家交互与刷怪等事件需要独立观测。纹理序列按 `.png.mcmeta` 的帧索引与持续时间更新。切片使用与主场景相同的时间，源方块数量按原坐标统计。

| 世界机制 | 输入与适用边界 |
|---|---|
| 移动活塞 | 读取 `blockState`、`facing`、`extending`、`source` 和进度，按源 DataVersion 解码方向字段。旧管线的短杆、终点隐藏和静止底座剔面使用不同的渲染配方。支持普通模型的快照。数字 `blockId/blockData` 活塞载荷、红石时序及任意世界形状剔面仍有限制。 |
| 信标 | 核对首层底座与已知遮光路径，按玻璃颜色生成分段。宿主可提供状态的遮光值。没有世界上界或可判定路径时报告未知。 |
| 末地门户、折跃门 | 现代端点使用天空与门户图层两张纹理。折跃门逐面查询邻居，年龄、冷却和维度高度影响光束。时间只能在已观察的事件内推进。1.16.5 的历史门户表面保留 `Unsupported`。 |
| 潮涌核心 | 根据可判定的水域与框架，或宿主的实际活动/猎杀观测，选择外壳、笼体、风和眼睛。眼睛跟随相机，局部时钟可由宿主提供。 |
| 材质时间 | 一个动画纹理最多 2,048 个图块，超出纹理数组层数保留首帧并警告。帧次序、每帧持续时间与插值由元数据驱动。历史保留当前帧 alpha 与较新 RGBA 插值按已核验客户端选择，未核验插值策略报告限制。 |

信标、门户与潮涌效果的本轮 CPU/资源端点为 1.16.5、1.17.1、1.19.2、1.20.6、1.21.4、1.21.5、1.21.8、1.21.9、1.21.11、26.1、26.1.2、26.2、26.3、26.4-snapshot-6、26.4-snapshot-7。每个端点仍分别判断资源、输入和机制。`RenderDiagnostics` 描述烘焙时的贡献，后续播放只更新画面参数。世界效果和移动模型的 `Model` 字段可包含失败或受限的具体原因。

## 数字版本输入

`ProjectionFormat.LegacySchematic` 对应 `Materials=Alpha` 的 MCEdit `.schematic`，`ProjectionFormat.LegacyAlphaChunk` 对应带 `Level` 的单个 16×128×16 `.dat` 区块。`Blocks` 与 `Data` 的长度和索引按各自格式校验，`.schematic` 支持 `AddBlocks` 高位。无 DataVersion 的文件以调用者选择的客户端解释，请把对应 JAR 放在候选列表首位。数字渲染器按 JAR 身份选择 terrain atlas 或按名称分开的纹理。未登记 ID、Metadata 和渲染类型保留源方块与诊断。仅含 `level.dat` 的世界元数据、Region 容器和 Anvil 分段区块缺少此入口所需的平面方块数组。

| 资源布局 | 经核验的精确客户端 |
|---|---|
| 根目录 `terrain.png` | a1.1.0、a1.2.6、b1.7.3、1.0、1.2.5、1.4.7 |
| `textures/blocks` 单独图块 | 1.5.2 |
| `assets/minecraft/textures/blocks` | 1.6.4、1.7.10 |

基础面、交叉植物、火把、作物、梯子和仙人掌等共享配方仍逐 ID 与 Metadata 判定。a1.1.0 与 1.2.5 还验证了各自的楼梯及栅栏规则。同编号在不同时代可有不同定义。源坐标与材料表保留数字身份；SDK 不尝试自动猜测无版本文件的年代。模型、相机和切片在居中坐标系内绘制，远离世界原点的区块仍保留局部方块尺寸。

## 嵌入物品与实体

`LoadAsync` 和 `ApplyResourcePackAsync` 在烘焙场景时读取源投影的 Block Entity 数据，并用目标客户端和当前覆盖包解析模型。营火使用四个 `fixed` 槽位，考古方块按 `dusted` 和命中面显露一个 `fixed` 物品，展示架使用三个 `on_shelf` 槽位，宝库使用 `shared_data.display_item` 和 `ground`。宝库采用固定旋转和可复现的堆叠偏移。`chiseled_bookshelf` 的占槽外观由普通方块模型产生。

目标由客户端文件的 SHA256 选择。源 `DataVersion` 单独决定 `Count/tag`、`count/components` 和实体封装。普通刷怪笼与试炼刷怪笼共享五种成年或静态模型：猪、羊、史莱姆、蜘蛛和洞穴蜘蛛。鞍、羊毛、蜘蛛眼和史莱姆外壳按各自的模型、纹理和材质生成。试炼状态控制实体可见性。公开调用顺序、线程及释放方式与普通投影一致。

P4 规格 `Capabilities/p4-compatibility.json` 登记了 55 个精确客户端身份和 15 个机制组。下表给出本轮最早验证到的目标。夹在两个端点之间的其他构建须单独登记。

| 承载者 | 首个已验目标 | 已验差异 |
|---|---|---|
| 普通刷怪笼 | 1.8.9 | 1.8.9 使用具名投影源。1.9.4、1.10.2 还处理相应源格式中的 `Pig`、`Sheep`、`Slime`、`Spider`、`CaveSpider`。 |
| 营火 | 1.14 | 历史 item model 与 override。1.21.4 出现现代 ItemModels 分派。 |
| 考古方块 | 1.19.4 | `SuspiciousSandRenderer` 与 1.20 的 `BrushableBlockRenderer` 共用显露布局。 |
| 试炼刷怪笼 / 宝库 | 1.20.3 / 1.20.5 | 这些端点含相应资源与配方。试炼实体与宝库堆叠各用独立显示状态。 |
| 展示架 | 1.21.9 | 三槽、四向与底部对齐。原版三叉戟在 `on_shelf` 选择物品图，盾牌选择 special。 |

`RenderDiagnostics` 的原因包含 `ItemContent` 或 `EntityContent`，`Model` 字段给出槽位、图层或失败的资源。`StaticLimited` 表示使用固定姿态，`Partial` 表示可见内容中有缺层，`KnownEmpty` 在内部计划中记录正常空槽或静态隐藏。未知源数据、非法值、资源失败和未实现的模型属性分别评估。`VisibleBlockCount` 及材料数量按源坐标计数。蜘蛛眼使用加色混合，盾牌纹样等共面层按声明顺序绘制。原版箱子 `MM-dd` 季节选择按静态日期 1 月 1 日求值。需要实时世界、时钟、幼体模型或在线玩家外观的输入仍有限制。

包 ID 与程序集名称均为 `RZeroF1.Minecraft.Projection`。

SDK 以 `ProjectionSession` 为使用单位。每个 session 持有当前投影文档、客户端资源归档、资源包、模型与纹理缓存、网格、切片索引、相机、D3D11 渲染器及诊断状态。每个视口创建一个 session，关闭视口时释放。

## 初始化与调用顺序

宿主提供 Minecraft 客户端 JAR 路径，并通过薄适配层取得 WinUI 渲染目标的 COM 指针。托管 SDK 不引用 XAML 或 WinUI 控件类型。

1. 在目标所属 UI 线程创建 session 和渲染目标。
2. 调用 `AttachRenderer` 或 `AttachSurfaceRenderer` 连接目标。
3. 调用并等待 `LoadAsync`，再处理输入、绘制、切片与截图。
4. 视口物理像素尺寸或 DPI 变化时调用 `ResizeRenderer`。
5. 卸载时停止帧回调，取消并等待未完成操作，再断开目标、解除绑定并释放 session。

```csharp
using RZeroF1.Minecraft.Projection;

using var session = new ProjectionSession();
var clients = installedClientJars.Select(path => new ProjectionClientSource(path));

session.AttachRenderer(panelIUnknown, pixelWidth, pixelHeight);

await session.LoadAsync(
    projectionPath,
    clients,
    resourcePackPath: optionalResourcePackPath,
    progress: progress,
    cancellationToken: cancellationToken);

session.RenderFrame(ProjectionMovementInput.None);
await session.ApplySliceAsync(
    axis: 1, minimum: 5, maximum: 5, cancellationToken);

byte[] png = await session.CapturePngAsync(cancellationToken);
ProjectionMemorySnapshot diagnostics = session.CaptureDiagnostics();
```

示例中的路径、指针、尺寸、进度对象与取消令牌由宿主提供。可以先加载 CPU 场景，再连接渲染器。新目标会上传当前场景与活动切片，并应用已有相机和动画时间。

## 线程与并发

连接、尺寸调整、绘制、相机更新、截图、断开和释放均在拥有渲染目标的线程执行。WinUI 接入统一使用 XAML UI 线程。

连接渲染器后，`LoadAsync`、`ApplyResourcePackAsync`、`ReloadAsync` 和 `ApplySliceAsync` 也从该线程调用并等待，保留 UI 同步上下文。SDK 在内部执行后台解析和网格构建，并在异步操作恢复后上传 GPU 资源，宿主无需额外将整个 session 操作放入 `Task.Run`。

同一 session 的加载、重载、资源包替换、切片、清理与释放由宿主串行安排，不能与截图或其他资源修改并发执行。场景修改期间可暂停帧回调；若继续调用 `RenderFrame`，应传入 `rendererBusy: true` 跳过绘制。该参数不会加锁，也不会禁止自由相机状态及其原生相机参数更新。

## 渲染目标与尺寸

`AttachRenderer(nint swapChainPanel, uint width, uint height)` 接收 `SwapChainPanel` 的有效 COM 指针和物理像素尺寸，通过交换链显示画面。

`AttachSurfaceRenderer(nint surfaceImageSource, uint width, uint height)` 接收 `VirtualSurfaceImageSource` 的有效 COM 指针和物理像素尺寸，将画面输出到 XAML 图像表面。宿主应创建不透明图像源，并绑定到 `Image` 或 `ImageBrush`。例如，以下代码位于引用 WinUI 和 C#/WinRT 的宿主中：

```csharp
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinRT;

var surface = new VirtualSurfaceImageSource(
    checked((int)pixelWidth), checked((int)pixelHeight), isOpaque: true);
var brush = new ImageBrush { ImageSource = surface, Stretch = Stretch.Fill };
viewport.Background = brush;

nint surfaceIUnknown = ((IWinRTObject)surface).NativeObject.ThisPtr;
session.AttachSurfaceRenderer(surfaceIUnknown, pixelWidth, pixelHeight);
```

宿主持有 `surface` 和绑定关系直至断开；上述借用指针的有效期依赖图像源对象，宿主不应对该借用指针额外调用 `Release`。如果适配层采用其他方式增加了 COM 引用，则由适配层成对释放自己的引用。SDK 通过接口查询保留并释放其自身引用与设备关联。

图像表面接口不接受普通 `SurfaceImageSource`。不要传入悬空指针或任意整数；SDK 无法验证任意地址的安全性。有效 COM 对象不支持所需接口、设备创建失败或原生操作失败时，通过 HRESULT 映射的托管异常报告；异常类型取决于 HRESULT，不保证统一为 `COMException`。

两个连接方法复用同一内部入口，原生端识别 COM 接口类型。已连接时再次连接不会替换目标，也不会应用新尺寸；切换输出前先 `DetachRenderer`。session 释放后调用连接方法会抛出 `ObjectDisposedException`。

调用 `ResizeRenderer(pixelWidth, pixelHeight)` 同时调整 GPU 目标及虚拟图像表面。尺寸为零时规范为 1 像素；任一边超过原生 D3D11 纹理尺寸上限时失败。物理像素尺寸通常由 `ActualWidth / ActualHeight × XamlRoot.RasterizationScale` 计算，宿主需要同时处理尺寸和缩放变化。未连接时尺寸调整不执行操作。

尺寸调整失败不保证保留原渲染目标，宿主应停止绘制、断开并重建。托管尺寸记录只在原生调整成功后更新。

图像表面路径每次实际绘制都刷新完整表面，当前实现不要求宿主注册虚拟图像更新回调。每次呈现仅在 GPU 内复制，不进行 CPU 回读或 PNG 编解码，也不创建独立刷新计时器。

该输出用于让 XAML 亚克力采样模型背景。卡片前方的实色遮挡、画刷配置、系统透明效果关闭或高对比设置都会影响实际显示，仍需在真实宿主中检查。

## 客户端资源

`ProjectionClientSource` 描述一个由宿主提供的客户端：

```csharp
var source = new ProjectionClientSource(
    Path: @"C:\Minecraft\versions\1.21.4\1.21.4.jar",
    Label: "1.21.4");
```

`Label` 可省略。SDK 会读取客户端归档中的 `version.json`，必要时使用归档文件名作为标签。

`DiscoverClientsAsync` 检查候选归档并返回 `ClientResourceInfo`，包含标准化路径、标签、`DataVersion`、显示版本标签与 SHA-256。当路径、标签、文件长度和修改时间均不变时复用发现结果：

```csharp
IReadOnlyList<ClientResourceInfo> clients =
    await session.DiscoverClientsAsync(clientSources, cancellationToken);
```

发现步骤可省略，`LoadAsync` 会执行相同检查。投影带有 `DataVersion` 时优先选择首个版本完全匹配的可读客户端；没有完全匹配时选择首个可读候选。没有可读客户端时加载失败。SDK 不负责下载或分发 Minecraft 客户端资源。

## 加载与重载

`LoadAsync` 接受 `.litematic`、`.schem`、数字 `.schematic` 或单区块 `.dat` 路径，以及客户端、可选资源包、进度和取消令牌。

```csharp
await session.LoadAsync(
    projectionPath,
    clients,
    resourcePackPath: null,
    progress: new Progress<ProjectionLoadProgress>(value =>
        Console.WriteLine($"{value.Stage}: {value.Completed}/{value.Total} {value.Message}")),
    cancellationToken: cancellationToken);
```

加载成功后，`Document` 保存投影，`SelectedClient` 标识使用的客户端，`Camera` 按文档边界初始化，`GetMaterialGroups()` 返回全场景材料统计。`MaterialIcons` 按方块状态键提供可用的 PNG 图标，`Warnings` 汇总有数量上限的解析、资源和模型警告。

`ProjectionDocument` 提供 `Format`、`DataVersion`、`Min`、`Max`、`Width`、`Height`、`Length`、`Blocks`、`Palette`、`Regions` 和 `EstimatedCpuBytes`。方块记录包含位置、调色板状态索引和可选区域名称。

文档在内部保留 Litematic 与 Sponge v2/v3 的 Block Entity 数据、源局部坐标、格式版本及来源记录。第三方 NBT 对象不通过公开 API 返回。Litematic 可由已知的赢家方块补充省略的类型 ID；显式错误 ID 不可信，Sponge 缺少必需 ID 也不可信。Sponge 的局部 `Pos` 加一次 `Offset`；Litematic 的局部坐标以 Region 最小角为原点，负尺寸也遵循此规则。重叠 Region 按文件顺序最后写入获胜，后写空气也移除旧方块和旧 payload；后写方块没有 payload 时不会继承旧记录。孤立、越界、重复或缺字段的数据产生警告；重复位置取最后一条，有效位置的损坏末条不会恢复旧内容。

新增数据受内部预算约束：最多 250,000 条 Block Entity、64 MiB payload 估算、单条 1 MiB；被重叠或坐标校验丢弃的记录也计入预算。NBT 解析限制 64 层、4,000,000 节点及 512 MiB 分配估算，分配列表前检查长度。超限或损坏数据使加载失败；取消和内存不足继续传播。`EstimatedCpuBytes` 包含保留的 payload；外部保留文档引用会继续保留这些托管数据，`Clear`/`Dispose` 只释放 session 的所有权。

`LoadAsync` 开始时先清理当前场景；失败或取消不保证保留原投影。`ReloadAsync` 使用当前投影路径及已选客户端重新加载，不自动保留此前应用的资源包，必要时由宿主重新应用。

`Clear` 释放当前文档、资源归档、CPU 网格、图标与切片缓存，并清空原生场景；已连接的渲染器保留，可继续加载下一个投影。

## 资源包与材料

`ApplyResourcePackAsync` 使用当前客户端与指定资源包重新构建场景，资源包优先于客户端资源。当前实现替换此前的资源包配置，不累积多个外部资源包层：

```csharp
await session.ApplyResourcePackAsync(
    resourcePackPath, progress, cancellationToken);
```

操作成功后更新模型、纹理、材料及切片索引，清空切片缓存并移除当前裁剪；当前文档及相机对象继续由 session 持有。

```csharp
string name = session.GetDisplayName("minecraft:stone");
var allMaterials = session.GetMaterialGroups();
var sliceMaterials = session.GetMaterialGroups(axis: 1, minimum: 5, maximum: 5);
```

`GetDisplayName` 返回资源中的显示名，缺少名称时回退到原方块名。材料分组包含名称、数量和带属性的状态变体；宿主应将返回集合视为只读结果，不修改内部对象。

## 切片

| axis | 坐标轴 |
| ---: | --- |
| `0` | X |
| `1` | Y |
| `2` | Z |
| `-1` | 移除切片 |

范围包含两端，`minimum` 与 `maximum` 使用投影坐标：

```csharp
await session.ApplySliceAsync(
    axis: 1, minimum: 10, maximum: 12, cancellationToken);
int count = session.VisibleBlockCount(axis: 1, minimum: 10, maximum: 12);
```

SDK 裁剪基础场景并生成新暴露的边界几何。CPU 边界缓存上限为 128 MiB，相同范围可复用缓存；超出上限时按插入顺序移除较早的缓存项，命中不会更新淘汰顺序。

传入 `axis: -1` 移除切片；设置 `rebuildBoundary: false` 时只更新裁剪范围，不重新生成或上传边界网格：

```csharp
await session.ApplySliceAsync(
    axis: -1,
    minimum: int.MinValue,
    maximum: int.MaxValue,
    cancellationToken,
    rebuildBoundary: false);
```

没有已加载场景时，`ApplySliceAsync` 直接返回；已加载场景时大于 2 的轴值抛出 `ArgumentOutOfRangeException`。`VisibleBlockCount` 与 `GetMaterialGroups` 使用相同的包含两端范围。

## 相机与逐帧绘制

`ProjectionCamera` 保存相机及模型边界，`Eye` 与 `Target` 描述当前视角。session 包装方法在修改相机后同步原生参数：

```csharp
session.RotateCamera(deltaX, deltaY);
session.PanCamera(deltaX, deltaY, viewportHeight);
session.ZoomCamera(wheelNotches);
session.FocusCamera();
session.ResetCamera();
session.SetCameraMode(ProjectionCameraMode.Free);
```

环绕模式下，旋转改变环绕角度，平移改变目标，滚轮改变距离。自由模式下，`RenderFrame` 使用 session 测量的帧间隔应用移动：

```csharp
var input = ProjectionMovementInput.Forward | ProjectionMovementInput.Right;
bool drawn = session.RenderFrame(input, speedScale: 1, rendererBusy: false);
```

`Fast` 加快移动，`Precise` 降低速度。`RenderFrame` 实际绘制时返回 `true`，未连接或 `rendererBusy` 为 `true` 时返回 `false`。宿主负责调用频率，SDK 不提供帧调度器。

## 截图与诊断

默认隐藏测试模型中的孤立玻璃板端帽。需要显示其原始几何时，可在创建 session 时关闭预览过滤：

```csharp
using var session = new ProjectionSession(new ProjectionRenderOptions
{
    HideIsolatedGlassPanes = false
});
```

该选项默认 `true`，仅隐藏原版普通/染色玻璃板中 north/east/south/west 四个连接属性全部显式为 `false` 的几何；也会隐藏用户有意摆放的此类玻璃板，不自动判断哪些是辅助支撑。设为 `false` 可恢复这些几何。连接中的玻璃板、缺少连接属性的状态、Mod namespace 均保留。投影文档、坐标、材料数量不变；主视图、切包和切片使用同一不可变策略。更换策略需新建 session，并按原生命周期释放旧 session。

过滤项在 `RenderDiagnostics` 中记为 `PreviewFilteredIsolatedGlassPane`，包含次数和源坐标样本；它是展示过滤，不是解析错误或正常不可见分类。花排上方的玻璃端帽因此可以从预览中移除，不需要改动花朵模型、Alpha 或源文件。

`RenderDiagnostics` 返回最近一次成功加载或切包的分组渲染诊断快照，未加载或 `Clear` 后为空。与其他 session 状态一样，由宿主在所属线程读取，不与加载、切包和释放并发访问；应先等待操作完成。已取得的快照不持有 Native 资源，可以在 session 释放后保留。

`ProjectionRenderDiagnostic` 包含 `SourcePath`、`ClientJarPath`、`BlockId`、完整 `Blockstate`、`Region`、`Reason`、`Model`、`Texture`、`Count` 和最多 16 个原始源坐标 `Positions`。`Count` 不受 `Warnings` 的 500 条上限截断；退化面的 Count 为面事件数，其余为对应状态/原因的方块发生次数。路径可能涉及隐私，宿主导出时应按需处理。

`Reason` 区分 `IntentionalInvisible`、`UnsupportedRenderer`、`EmptyModelUnknownIntent`、`MissingBlockstate`、`NoMatchingVariant`、`InvalidBlockstate`、`MissingModelOrParent`、`InvalidModel`、`InvalidModelGeometry`、`UnresolvedTextureReference`、`MissingTexture`、`TextureDecodeFailure`、`InvalidAnimationMetadata`、`DegenerateFace` 和 `WaterloggedFluidUnsupported`。普通渲染失败输出黑紫单位立方体；空气、屏障、光源方块和结构空位保持不可见。占位不表示专用 renderer 已实现，也不作为邻面剔除的可信遮挡体。

组合计划增加 `Capability.<总体结果>.<贡献>.<状态>`，例如 `Capability.Partial.Text.UnknownData`、`Capability.Partial.SpecialModel.Unsupported`、`Capability.StaticLimited.Fluid.StaticLimited`。未知版本/类型另记 `Capability.<总体结果>.UnknownVersion`、`UnknownType` 或 `UnknownRenderPath`；payload 身份问题另记 `MissingBlockEntityId`、`BlockEntityTypeMismatch`、`UnknownBlockEntityAssociation`。同一源方块可产生多个诊断组，不能将各组 Count 相加作为材料或源块总数。

P2 在内部将静态专用部件烘焙到同一批次路径。`ProjectionPose`、`ProjectionPartGraph`、`ProjectionCuboid`、`ProjectionQuad` 和 `ProjectionMaterialRequest` 分离模板、实例姿态、枢轴、镜像、逻辑画布与材质角色。`ProjectionSpriteResolver` 处理 direct、atlas `directory`/`single`/`unstitch`/`filter` 子集、静态首帧和资源代际；逻辑画布、裁剪单位和 PNG 实际像素尺寸分别保存，裁剪只映射一次。

P2 首批静态配方的资源验证端点为 1.19.2、26.2、26.3；另验证 1.14.4 的 Double128 箱子。其他登记端点按各机制兼容规格选择，不因版本登记自动取得所有模型支持。箱子/陷阱箱/末影箱、潜影盒、实体床、钟、共享七部件书、陶罐基础和铜傀儡四姿态通过现有 `ProjectionMaterialBatch` 与 Native 上传。开合、摆动和翻页使用有记录的静态姿态并报告 `StaticLimited`；雕像的四种静态姿态不依赖活体动画。26.2/26.3 床继续走普通 Block Model。

P3 在同一生产流程中增加有序旗帜染色/Pattern 表面、陶罐四面 Sprite、Font/Glyph 与静态头颅。旗帜的定向 CPU/GPU 验证资源端点为 1.19.2、26.2、26.3。陶罐的 CPU/资源测试覆盖 1.19.4、1.20、1.20.6、1.21、1.21.1、1.21.3、1.21.4、1.21.5、1.21.11、26.1、26.1.2、26.2、26.3、26.4-snapshot-6；其中 1.19.4、1.20、1.20.6、1.21、26.1、26.2、26.3、26.4-snapshot-6 有 D3D11 读回图像。列表 `shards/sherds`、命名四面模板、`minecraft:provides_pottery_pattern` registry/inline asset 与显式组件移除分别适配；明确默认面为 `KnownEmpty`，未知项目不依据自定义物品后缀猜图案。上述测试不表示所有方块外观或其间版本均已验收。

固定生物头的共享配方完成 20 个精确客户端的 CPU/资源验证：1.17、1.17.1、1.18、1.18.2、1.19、1.19.2、1.19.4、1.20、1.20.6、1.21、1.21.1、1.21.3、1.21.4、1.21.5、1.21.11、26.1、26.1.2、26.2、26.3、26.4-snapshot-6。按各客户端实际存在的头型核对，包含逻辑画布、UV、几何、16 档地面旋转、四向墙挂及僵尸外层；Dragon/Piglin 固定在 animation position=0，报告 `StaticLimited`。模型逻辑画布与资源包实际像素尺寸独立，Dragon 为 256x256，Creeper/Skeleton 为 64x32。以上名单不扩展为早期头模型、在线玩家皮肤或所有外观机制均兼容。

字体资源解析支持 bitmap、legacy Unicode、Unihex 与 reference 子集；Unihex 等外部字体对象需在配置的本地资源对象中可用。告示牌/悬挂牌文字虽已进入生产网格，但存在单个字符上下/左右翻转、贴板位置及双面布局缺陷，尚未通过视觉验收；颜色、粗斜体、下划线和发光轮廓等样式不具备完整原版等价实现。头颅仅使用固定生物贴图或可定位的本地皮肤 patch；不提供账号/Profile URL 联网下载、认证和刷新。原版照明、发光眼睛等附加层和动画不在静态图像验证范围内。

P2 的材质角色映射到既有 Opaque、Cutout、Blend 三种 Native 模式。特殊主体的主网格不会被邻居剔面，切片用现有世界平面裁剪，不额外上传重复主体或自动封口。每次烘焙按状态与规范化可见数据复用局部网格，缓存不跨文档或资源代际；模板缓存和特殊输出分别受内部预算约束，超限抛出 `InvalidDataException`，取消继续抛出 `OperationCanceledException`。公开 API、Native ABI 和旧 P/Invoke 保持不变。

贡献状态包括 `Resolved`、`StaticLimited`、`KnownEmpty`、`DisabledByPolicy`、`UnknownData`、`ResourceFailure`、`Unsupported`。内部计划保留每项需求、状态、证据和源身份；公开诊断聚合未满足需求及静态限制，正常完成、已知空和默认关闭的调试贡献不逐条发出警告。普通底座成功且附加内容缺失为 `Partial`，保留底座；没有可用主体时继续占位。真实损坏覆盖仍报告资源错误，不借专用路径隐藏。`Full` 仅指本次已声明贡献全部满足，明确空的内容可满足其条件；它不代表全部游戏效果或动画已经支持。

资源 Profile 由实际打开的客户端归档 SHA256 匹配原版身份登记，显示标签、目录名及资源包不能替代客户端身份。文档的原始 `DataVersion` 单独选择数据适配器；未识别的源版本保留 payload 并报告数据未知，不自动使用相近版本。登记客户端是机制研究基础，可在增加可信身份和机制证据后扩展，并非渲染体系的支持上限。物品/实体显示、完整文字排版、外部皮肤解析和动态效果仍有未实现范围。

普通 JSON 和基础流体使用原有烘焙流程。计划按源方块建立，附加贡献不增加材料或切片源块数量。切包创建新资源代际并重新生成计划；计划不以 Palette state 缓存各位置的外观。计划预算为 256 MiB 估算，超限抛出 `InvalidDataException`，不作为某个方块未支持继续执行。场景内存估算包含计划。原有 session 串行调度、取消并等待后释放的线程契约继续适用。

纹理在 Windows x64 的 WIC 路径校验。关闭动画时，按 `.png.mcmeta` 动画尺寸和首个帧序索引静态取帧；启用动画时，受支持的材质按 Session 时间采样。无动画元数据的非正方形纹理保留尺寸。单张解码纹理上限为 16M 像素、任一边 16384；超限抛出 `InvalidDataException`，内存不足仍传播，不伪装成缺失材质。加载和烘焙也需要配套 Native DLL，但不要求先连接视口。内部成对初始化/释放线程 COM，支持后台加载；旧 Native DLL 不可与新增图像解码入口的托管程序集混用。

基础流体处理邻接、层级高度和面剔除，水走 Alpha Blend、岩浆走不透明深度。Session 动画时钟不推进流体模拟。完整含水流体几何、生物群系光照和高级阴影仍未实现；含水方块的普通几何保留，并单独输出能力诊断。Block Entity Renderer 的支持范围见上文逐机制说明。

`CapturePngAsync` 在原生端重新绘制当前场景但不呈现，随后回读颜色纹理并编码为 PNG。需要已连接渲染器，并从其所属线程调用：

```csharp
byte[] png = await session.CapturePngAsync(cancellationToken);
await File.WriteAllBytesAsync("projection.png", png, cancellationToken);
```

截图只包含渲染器画面，不包含宿主叠加的 XAML 控件。虽然接口返回 `Task`，回读与编码当前在调用期间完成，不应视为后台任务；取消令牌在截图开始前检查，不支持中断已开始的 GPU 回读或编码。

`CaptureDiagnostics` 返回进程私有内存、工作集、托管内存、文档与网格估算、资源缓存、切片缓存和原生 GPU 资源估算：

```csharp
ProjectionMemorySnapshot snapshot = session.CaptureDiagnostics();
Console.WriteLine($"GPU 估算：{snapshot.GpuBytes} 字节");
```

`GpuBytes` 为网格缓冲区、去重纹理和 `宽 × 高 × 12` 字节的颜色、深度及呈现缓冲区估算之和。不包含合成器内部缓存，也不等同于驱动报告的分配总量。

## 异常、取消与恢复

加载、客户端发现、资源包替换、切片及截图接口接受 `CancellationToken`。支持检查取消的位置可能抛出 `OperationCanceledException`；宿主需要等待操作结束后再清理或发起下一次修改。

`LoadAsync` 开始时清理当前场景。失败后可重新加载。指定动画时间或输入时，取消检查位于整组帧参数提交前，失败时保留上一帧。切包或上传切片边界失败时，session 会尝试恢复此前的场景和切片；若恢复上传失败，会断开目标并保留 CPU 场景。设备丢失、尺寸调整或绘制失败时，停止帧回调并断开目标，再连接有效目标。连接会重新上传已加载的场景。

无效投影可能抛出 `ProjectionFormatException`、`IOException` 或相关解析异常。没有可读客户端、未连接就截图或未加载就替换资源包等状态错误抛出 `InvalidOperationException`；参数错误按接口抛出 `ArgumentException` 及其派生类型。原生错误通过 HRESULT 映射为托管异常。

已释放后，加载、发现、资源包替换、切片、连接与 `RenderFrame` 等带生命周期检查的入口会抛出 `ObjectDisposedException`。并非所有读取或清理方法都执行该检查；宿主仍不得在释放后继续使用 session。

## 所有权与卸载

宿主拥有 UI 对象、帧回调和输入事件订阅；SDK 拥有场景、归档、缓存及其原生资源。卸载建议按以下顺序执行：

1. 停止帧回调和新的输入、加载请求。
2. 取消并等待未完成的异步操作，避免与释放并发。
3. 在目标线程调用 `DetachRenderer`。
4. 清空 `Image.Source` 或 `ImageBrush.ImageSource`，解除宿主事件订阅。
5. 调用 `Dispose`；重复释放不会重复销毁资源。

`DetachRenderer` 释放原生渲染器及其 COM 引用，但保留 CPU 场景。在目标所属线程重新连接时，SDK 会重新上传已加载的场景与活动切片，并恢复相机和最近的动画帧，无需重新读取投影。`Dispose` 先销毁渲染器，再释放场景和资源归档。

仅支持 Windows x64。其他 Runtime Identifier 会使 SDK 构建显式失败。
