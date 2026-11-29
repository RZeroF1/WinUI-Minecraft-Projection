# Minecraft Projection D3D11 原生渲染器

此目录提供项目自有的 Direct3D 11 桥接层，负责交换链或 XAML 图像表面输出、纹理解码、网格上传、绘制与像素回读。GPU 资源由渲染器持有，直到 `renderer_destroy`。

Minecraft 资源查找、方块状态选择、模型与网格构建、缓存策略和引擎诊断逻辑保留在托管 SDK。C ABI 仅在上传调用期间借用调用方缓冲区；原生端将数据复制为自身持有的 D3D11 资源。

`renderer_mesh` 保留原有参数与顶点布局。材质模式 0、1、2 分别为不透明、裁切和常规透明。模式 3 为有序裁切，共面物品层与盾牌纹样允许相等深度并写入深度。模式 4 为蜘蛛眼等静态加色层，测试相等深度并保留深度缓冲。绘制依次执行不透明、普通裁切、有序裁切、加色和常规透明。常规透明按批次中心从远到近排序。新增托管入口需要随包 Native DLL。

`renderer_clip` 使用场景居中坐标中的闭区间。顶点着色器先应用动态批变换，再输出到两个切面的有符号距离。片元按插值后距离的符号裁剪，共面顶点的零距离保留整个面。原三角形的光栅化深度用于共面材质层合成。该规则适用于主场景与切片边界的所有材质。

## 程序化材质

`renderer_mesh_ex` 接受额外的次纹理句柄和主场景动态批标记。几何、可见面、世界数据和纹理身份由托管 SDK 决定。Native 按以下模式绘制：

| 模式 | 输入与行为 |
| --- | --- |
| 5 · 末地传送门 | 主纹理为 End Sky，次纹理为 End Portal。按屏幕投影坐标采样 15 层图案并叠加天空底色。输出不透明并写深度。 |
| 6 · 末地折跃门 | 使用相同纹理与投影坐标，图案增加为 16 层。 |
| 7 · 光束核心 | 单纹理以重复寻址采样，乘顶点颜色。核心不透明并写深度。 |
| 8 · 光束外层 | 使用同一采样方式，进行源透明度混合。外层与普通透明批一起排序，测试深度并保留深度缓冲。 |

门户时间采用 `(ticks % 24000) / 24000`，从固定相机重绘同一时间可重现同一结果。SDK 使用自己的相机、裁剪和场景背景。原版维度雾、预着色器时代的门户以及采用 OIT 的新版客户端仍有视觉差异。

## 增量更新

`renderer_apply_frame` 在渲染线程一次提交当前场景的稀疏更新及绝对 tick。每条 `BatchFrame` 依次包含 `int32` 主场景批号、行主序 `float32[16]` 仿射矩阵和 `float32[2]` UV 偏移，大小为 76 字节。批号从零开始，按主场景上传顺序分配。变换与 UV 偏移作用于不可变网格，稀疏更新省略的批次继续使用上一次状态。按相同批号发送单位矩阵和零偏移可恢复原始位置、UV 和排序中心。整场景清除后，时间归零，重新上传重新分配批号。切片边界批由宿主另行上传。

`renderer_apply_frame_ex` 在相同前缀后追加 `float32[2]` UV 缩放，单条 84 字节。着色器计算 `baseUv * uvScale + uvOffset`，旧入口和新上传批次使用单位缩放。网关光束在同一更新组提交高度、UV 缩放和滚动。

原生端先校验完整更新组，再检查设备状态和可选的原子取消标记。校验失败、设备已丢失或提交前观察到取消时，所有批次和时钟保留上次成功状态。进入提交后，调用同步完成整组更新。裁剪和透明排序使用变换后坐标。更新只更改绘制常量，网格缓冲区保留。

`renderer_texture_create_animation` 将按行排列的等尺寸帧 atlas 解码为一个 D3D11 纹理数组，最多 2,048 个纹理层，各层独立生成 mip。每条时序项为 `int32` 帧索引和正数 tick 时长。插值模式 0 使用离散帧，1 在线性混合中包含 alpha，2 保留当前帧 alpha。插值权重采用整 tick 与当前帧时长，当前帧与下一帧使用相同采样设置，末帧可与首帧混合。托管 SDK 根据客户端 JAR 的精确 Profile 为声明插值的纹理选择模式。未审核的客户端继续播放离散帧，同时记录 `TextureInterpolationProfileUnknown`。

主场景与切片共享绝对 tick，空批次更新也推进材质和门户。SDK 按场景持有可复用的纹理句柄，网格另持有绘制所需 SRV。清理和销毁会释放这些引用。GPU 估算对两个纹理槽及共享纹理数组的各级 mip 去重计数。

## 输出方式

- `SwapChainPanel`：创建合成交换链，通过 `ISwapChainPanelNative` 关联并呈现。
- `VirtualSurfaceImageSource`：通过 `IVirtualSurfaceImageSourceNative` 关联设备，先绘制到离屏纹理，再调用 `BeginDraw`、GPU 复制及 `EndDraw` 写入 XAML 表面。

两种方式共用 `renderer_create` 和后续 C ABI。图像表面路径每次复制完整视口，使用 XAML 返回的目标纹理子资源与偏移；日常呈现不进行 CPU 回读。主动截图重新绘制当前场景，再回读颜色纹理，供托管端编码 PNG。

## 构建

仅支持 Windows x64。通常由 SDK 项目的 MSBuild 目标调用 `build.cmd`，无需单独构建。先安装 .NET 10 SDK 和 Visual Studio C++ Build Tools，再在仓库根目录执行：

```powershell
dotnet build src/RZeroF1.Minecraft.Projection/RZeroF1.Minecraft.Projection.csproj -c Release -r win-x64
```

SDK 固定下载 `Microsoft.WindowsAppSDK.WinUI` `2.3.9` 以获取 ABI 头文件。`build.cmd` 接受架构、输出目录和 WinUI include 目录三个参数；目前应使用 `x64`。原生渲染器链接 Windows 提供的 D3D11、DXGI、着色器编译、WIC 与 COM 库，输出 `rzero_projection_d3d11.dll`。

## 生命周期

创建、绘制、调整尺寸、回读和销毁均由宿主在拥有渲染目标的线程调用。WinUI 图像表面路径要求 XAML UI 线程。断开时解除目标关联，清理上下文状态并释放 COM 与 GPU 资源。设备丢失或尺寸调整失败后应销毁渲染器、重新创建并重新上传场景。

接口、线程与宿主释放顺序见 [API 文档](../../docs/api.md)，整体所有权见 [架构文档](../../docs/architecture.md)。
