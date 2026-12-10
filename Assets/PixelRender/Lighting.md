# 延迟卡通光照

## 连通性艺术 AA

`PixelToonLighting` 的 `Connectivity AA` 开关默认开启，`AA Threshold` 默认 0.875，`AA Strength` 默认 1。卡通直接光分档后，局部连通指标低于阈值且亮度高于第一亮档时，减去 `strength / (bands - 1)`。自发光不参与降档。修正后的直接光进入 GI；最终合成仍沿用原描边。此功能不处理 GI 水彩化，也不对最终画面做模糊。

算法参考 [SloanePixelartURP 的连通统计与着色修正](https://github.com/SL0ANE/SloanePixelartURP/tree/1738732ad202a4d79d575005d9b85c2f12876d8f/Assets/SloanePixelartRenderPipeline)。在每个最终像素对应的信息缓冲区域建立采样网格，用深度与法线的双向切平面预测误差判定四邻接，再从中心所属表面局部泛洪。统计连通样本，以及“连通或比中心更近”的样本比例；后一项供 AA 使用。`AAConnectivity` 为最终像素尺寸 RGBAHalf：R 连通比例，G 连通或更近比例，B 阈值命中，A 中心有效遮罩。

适配差异：信息图严格为输出的整数倍率（1..7，默认 3），每个输出像素遍历所属 s×s 块的全部信息 texel，以 s² 归一化。中心及泛洪种子统一为块内 floor(s/2)，偶数倍率固定选择较大索引的中心；与预览、合成和描边共用 PixelSampling.hlsl。避免上游偶数尺度含端点窗口导致的重复计数。几何法线目前使用已有 WorldNormal；示例没有法线贴图。1:1 分辨率只有一个样本，不产生这种边缘 AA。

统计纹理由光照组件管理，输出尺寸变化时重建，禁用时释放。关闭 AA 时跳过连通统计着色，清为全连通；每帧无 CPU 回读。局部泛洪增加 GPU 工作量，尚无帧率保证。

菜单 `Tools > TA > Pixel Render > Lighting > Enable and Verify Connectivity AA` 在预览场景验证 Shader、比例范围、边缘降档、零强度旁路、自发光不变和资源重建，再为当前小屋启用 AA，保留相机及光源设置。报告 `Library/PixelAA-validation.txt`，对照图 `Preview/AA/Off.png`、`On.png`。

小屋 `PixelRenderDemo.unity` 的 Pixel Camera 上添加并启用 `PixelToonLighting`。菜单 `Tools > TA > Pixel Render > Lighting > Integrate and Verify Toon Lighting` 接入现有场景并验证，不重建场景或改变相机参数。

流程：五张表面 MRT（含烘焙漫反射光照） → 信息分辨率的卡通直接光与自发光 → 最终像素分辨率合成 → 连接式描边 → Point 放大。几何采集解码烘焙光照，直接光在采集后计算。

`DirectRadiance` 是线性 RGBAHalf，RGB 为 `albedo × (1 − metallic) × Σ(分档 N·L × 光源颜色 × 强度 × 衰减) + emission`，A 为覆盖。它自动成为 GI 输入；`External Radiance` 留空即可。显式外部纹理仍有更高优先级。GI 不反馈至自己的输入。

材质用 `Pixel Metallic` 和 `Pixel Smoothness` 控制着色。两项各以 5 位存入世界法线的 A 通道。像素相机的直接漫反射、高光和环境镜面使用 [Sloane 的着色公式](https://github.com/SL0ANE/SloanePixelartURP/blob/1738732ad202a4d79d575005d9b85c2f12876d8f/Assets/SloanePixelartRenderPipeline/Shaders/Includes/Passes/ShadingPass.hlsl)。直接漫反射先将距离和聚光衰减乘入 `N·L`，再做 `1/2.2` 曲线和调色板分阶。直接镜面用 `pow(N·H, exp2(5 × Smoothness + 1))`，乘灯光衰减后固定分两档，最后乘光滑度和材质高光色。镜面项使用相机的视轴。GI 的追踪源使用直接漫反射和自发光。

打开 `PixelMaterialPreview.unity`，在 Game 视图比较同色的六个材质球。上排为非金属，下排为金属，光滑度从左到右为 0、0.5、1。像素相机上的 `EnvironmentOnly` 单独显示环境反射，`DirectOnly` 显示直接光和自发光，`Composite` 显示合成结果。

`Environment Reflection` 接受线性 HDR Cubemap，建议在导入设置中启用 Specular 卷积生成 mip。粗糙表面采样更低分辨率的 mip，金属反射按基础色染色，Fresnel 项随视角变化。该项在最终像素合成时计算，仅作用于配置了贴图的像素相机；`Environment Intensity` 为 0 时关闭。

环境镜面沿用 SloanePixelartURP 的分阶位置。先在 `N·V = 0.5` 处分为两档，再计算四次方 Fresnel 并按材质反射率衰减。触发 Connectivity AA 时，边缘像素偏移一档，去掉额外的 Fresnel 增亮。Cubemap 保留原始 HDR 亮度和颜色。正视的非金属镜面项为零，金属保留由基础色染色的反射。参见 [Sloane GI 源码](https://github.com/SL0ANE/SloanePixelartURP/blob/1738732ad202a4d79d575005d9b85c2f12876d8f/Assets/SloanePixelartRenderPipeline/Shaders/Includes/Passes/ShadingPass.hlsl#L168)。

烘焙间接漫反射使用 `0.96 × (1 − Metallic)` 的材质权重。TA 使用现有像素信息缓冲，Sloane 的材质抖动偏移、法线描边偏移和 Rim Light 遮罩在此以中性值处理。

支持本场景中启用的 Directional、Point、Spot Light，最多 16 盏，按场景遍历顺序选取；运行时属性 CapturedLightCount/OmittedLightCount 提供数量。点光采用有限范围的平方平滑衰减与近距离上限，聚光额外乘内外锥插值。使用光源颜色、强度、色温、位置、方向、范围及 Culling Mask，逐像素按被捕获对象的 Layer 判断遮罩。强度为本示例的艺术控制值，不承诺匹配 URP 的物理曝光或单位。

- `Light Bands`：主方向光 2–6 档，默认 3 档。优先使用被捕获的场景 Sun，否则使用最强的方向光。其余灯固定 3 档。材质旧 `_Steps` 只用于 Scene 视图的前向 Pass。
- `Direct Intensity`：控制直接光强度，同时改变 GI 的入射源；不缩放材质自发光。
- `GI Intensity`：缩放合成时的烘焙间接漫反射。
- `Exposure` 调整送入显示相机的线性 HDR 亮度。材质预览由 `PixelScreenBloom.asset` 的 URP Neutral 在 Bloom 之后做色调映射。像素合成里的 `Tone Mapping` 是可选的 Reinhard 映射，预览中关闭以保留 Bloom 所需的 HDR 峰值。可将 Volume 的 Tonemapping Mode 在 Neutral、ACES 和 None 之间切换。
- `View`：Composite 合成、DirectOnly 直接光与自发光、GIOnly 间接光、SourceRadiance 查看显示映射后的追踪源、Off 回到原 PixelCamera/GI 显示。

启用光照时，以 `PixelToonLighting.View` 切换光照调试；原 `PixelCamera.View` 的基本色、法线、深度等调试仍优先显示。GI 组件负责计算，自己的展示 View 在光照组件接管输出时不参与最终呈现。

在 `GIOnly` 查看烘焙漫反射。像素采集按 URP `SAMPLE_GI` 的传统路径选择数据：有烘焙 Lightmap 时按 UV2 和 Renderer 的 atlas 变换采样，支持方向与非方向 Lightmap。其余对象使用插值后的传统 Light Probe SH，场景环境探针提供回退。Toon 材质的 Meta Pass 提供烘焙用反照率和自发光。拖尾缓存随同表面属性保存烘焙光照。SSGI 保留为独立调试路径。

Composite = 直接漫反射 + 高光 + 环境反射 + 自发光 + (烘焙光照 × GIIntensity × 基本色) × 0.96 × (1 − Metallic)。先在显示端曝光与压缩 HDR，再用已有 Connectivity 标志从近侧邻居取着色后的颜色生成远侧描边。只在 Composite 开启描边，其他光照视图便于检查数据。

限制：当前没有阴影贴图或屏幕空间直接光遮挡，因此灯光可穿过遮挡物；Light.Shadows 暂不参与计算。环境反射使用相机指定的 Cubemap。局部反射探针混合、法线贴图、Cookie、IES、烘焙光照和区域光尚未接入。GI 仍受单层屏幕深度和离屏信息缺失限制。GPU 资源由光照组件管理，信息分辨率变化时重建，禁用时释放；常规帧不执行 CPU 回读。

报告 `Library/PixelToonLighting-validation.txt` 覆盖 Shader 编译、无光时等于自发光、方向光/点光贡献、聚光锥方向、剔除遮罩、直接光注入 GI、无历史反馈、有限 HDR 值及重建/释放。预览在 `Preview/Lighting`。

材质预览默认启用 `Luminance Steps Per Stop = 2`，按半档曝光量化线性亮度。每个像素的 RGB 使用同一缩放倍率，保留原来的通道比例和 HDR 范围。设为 1 可加粗明暗分阶，设为 0 可关闭。关闭后仍可单独指定 `Screen Palette Lut`。`MergedPaletteLut.png`（1024×32）是此前的 19 色配色实验。可修改 `Docs/PixelRender/bake_merged_palette.py` 的色卡和明度阈值，再运行该脚本重烘焙。换成 `NeutralPaletteLut.png` 可对照逐通道量化。可换成 `SloanePaletteLut.png` 查看上游 `Test_2.png` 的配色。光照合成后，显示相机在原始像素网格上逐像素查表，以 sRGB 的 B 选择横向切片、R 选择列、G 选择行，并用 Point 采样取色。查表后才整数放大，随后执行屏幕 Bloom 和 Neutral。LUT 输出限制在 0–1，启用时会压掉原有 HDR 峰值。清空贴图即可对比。自定义贴图采用 `N² × N` 横条布局，按 sRGB 导入，关闭 mipmap 和压缩。原版贴图许可见 `SloanePaletteLut.LICENSE.txt`。
