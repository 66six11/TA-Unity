# Mesh Cloud

用 GPU 从三维密度场提取云的等值面。打开 `Assets/MeshCloud/Mesh Cloud.unity` 即可预览，进入 Play Mode 后风会持续移动云内部的噪声。也可以在自己的场景中添加 **Mesh Cloud Volume** 组件。

| Inspector 参数 | 效果 |
| --- | --- |
| Shape | Cumulus 生成独立云团，Cloud Layer 按水平覆盖场生成铺展云层，Photon Layer 生成 Photon 低云，Photon Congestus 生成高耸积云，Photon Cloud Layers 组合低层、中层和按天气出现的 Congestus。Photon World Weather 针对俯视大世界，用连续低层和局部对流组织云海。 |
| Chunks Across、Chunk Size、Fine Cells | 控制 XZ 两轴的块数、每块尺寸和每轴最细采样数。Fine Cells 会对齐最粗级的采样步长。 |
| Coverage、Detail | 调整云团的饱满程度和表面扰动。 |
| LOD Mode、LOD Camera | Anchor 按锚点选择细块。Orthographic Screen 按正交相机的缩放和可见范围选择细块。LOD Camera 留空时使用 Main Camera。 |
| Vertical Chunks | Y 方向体积高度，以 Chunk Size 为单位。采样间距一致，增加高度也会增加 Y 轴采样数。 |
| LOD Levels、LOD Ring Width | 选择 1–4 个级别，以及视口或锚点外每圈维持同一级的块数。相邻块最多相差一级。 |
| Max Coarse Cell Pixels | 正交视图中允许的粗体素边长投影像素数。正交视口内使用满足阈值的最粗可用级别，视口外按圈逐级降低。 |
| LOD Anchor、Fine Span | 以锚点的 XZ 位置选择连续的高精度区域。未指定锚点时使用 Main Camera。0 表示全粗，3 表示 3 × 3 的细块区域。 |
| Stitch LOD、Show LOD | 开关接缝三角形，或以青色标记细块、紫色标记粗块、橙色标记过渡面。 |
| Animate、Wind、Updates Per Second | 控制噪声随风移动的方向、速度及 GPU 重建频率。 |
| Material Override | 可替换 URP 云表面材质。用 `TA/Mesh Cloud Surface` 创建材质可编辑分档阈值、天空配色和屏幕抖动。 |

## 大面积云层

打开 `Assets/MeshCloud/Wide Cloud Layer.unity` 看云层远景。示例使用 7 × 7 个水平块，每块宽 32，密度场覆盖 224 × 224 个 Unity 单位。水平覆盖场控制云块和空隙，同时影响云顶抬升。Play Mode 中风会移动覆盖场及表面噪声。

相机附近使用 2 × 2 个细块，每轴 20 个体素单元。其余块每轴 10 个单元。网格随相机位置切换 LOD，默认配置下顶点和索引缓冲共约 40 MiB。提高 **Coverage** 可以让云层更连贯，**Show LOD** 可以检查接缝分布。

## 等距云海

打开 `Assets/MeshCloud/Isometric Cloud Sea.unity` 并查看 Game 视图。场景使用 13 × 13 块，每块宽 48，覆盖 624 × 624 个 Unity 单位。相机为正交投影，偏航 45°，俯角约 35.26°。

在 Main Camera 上调整 **Orthographic Size** 或横向移动相机即可检查 LOD。画面里的同尺寸体素具有相同的投影边长，粗细选择不会随相机的视线深度变化。默认阈值是 18 像素。放大时，将视锥覆盖的块包成一个连续矩形，按投影边长选择视口级别；矩形外按圈逐级降低，由 Transvoxel 缝合边界。缩远至最粗级也符合阈值时，整层统一使用最粗级。游戏视口的像素高度也参与计算。

## Photon 云形塑造

打开 `Assets/MeshCloud/Photon Isometric Cloud Sea.unity`。示例沿用 624 × 624 的云域、正交等距相机和屏幕空间 LOD，云形由 **Photon Layer** 生成。

**Photon Profile** 可选 `Assets/PhotonCloudShapes` 下的 Sparse Cumulus、Broken Stratocumulus 或 Overcast Stratus。该材料提供区域覆盖、积云与层云混合、云层厚度、云团尺度以及原有的 Coverage、Bubbly、Swirley 纹理。示例使用从 Broken Stratocumulus 调出的网格预设。**Coverage** 给预设的覆盖率增加偏移，**Detail** 缩放两层 Worley 侵蚀。**Photon Iso Density** 控制等值面的位置，升高时会收掉更多稀薄云缘。

覆盖图先决定水平云形，垂直剖面再压低云底密度并限制云顶，两层 Worley 只侵蚀较稀薄区域。结果写入同一张 GPU 三维纹理，供等值面提取和云表面自遮蔽使用。编辑预设材料后，可从组件菜单执行 **Rebuild Mesh Cloud** 刷新静态预览。 [Photon v1.4 原包许可](../PhotonCloudShapes/Photon-License.txt)

## Photon Cumulus Congestus

打开 `Assets/MeshCloud/Photon Congestus.unity`。这个场景用 Photon 独立的 Congestus 密度层生成网格，沿用 720 × 720 云域和四级 LOD。GPU 依次计算覆盖图阈值、高度相关的横向风偏移、顶底衰减、两频 Swirley 侵蚀以及随高度变化的密度抬升。工程里的 Coverage 和 Swirley 纹理与该上游提交的资源字节一致。 [Photon 密度函数](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/include/sky/clouds/cumulus_congestus.glsl)

| 控件 | 对应含义 |
| --- | --- |
| Congestus Altitude、Thickness | Photon 云底海拔和厚度倍率。源层厚度为 `Altitude × Thickness`，因此 400 × 32 = 12,800 Photon 米。 |
| Congestus Coverage、Size、Detail | 对应上游参数，分别控制覆盖阈值、覆盖图采样尺度和 Swirley 侵蚀强度。 |
| Weather Temperature、Humidity、Wind、Low Cloud Coverage | 输入上游天气权重。暖、湿和强风提高 Congestus 权重，低云覆盖过高时会压低乃至完全抑制它。 |
| Cumulus Wind Speed、Angle | 密度函数实际读取的低云风速和风向参数，控制平流和高度切变。 |
| Photon Meters Per Unit、Congestus Sea Level、Congestus Origin | 把 Photon 米换算到 Unity，放置海平面，并把原版 30–50 km 远处云带锚定在模型空间。 |
| Photon Iso Density、Vertical Chunks | 等值面阈值和体积的垂直采样范围。阈值越高，保留的云芯越小。 |

示例天气为温度 0.88、湿度 0.56、风 0.95，使用原版 400 × 32 的垂直参数和 120 Photon 米/Unity 单位。网格采用同一张密度场做等值面提取和分档光照。上游的远处云带以观察点为基准，示例将位置固定下来，使平移等距相机时云形保持在原地。 [Photon 天气权重](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/include/weather/clouds.glsl#L8-L44) · [Photon 参数定义](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/settings.glsl#L222-L232)

## Photon 全覆盖云海

打开 `Assets/MeshCloud/Photon Overcast Panorama.unity` 查看 1,920 × 1,920 的等距云海。示例沿用 Photon 的分层思路，以 Overcast Stratus 低云预设打底，叠入随天气变化的 Altocumulus / Altostratus 密度，以及有利天气下的远处 Congestus。三个体积层在提取等值面之前取密度并集。 [Photon 云层合成](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/include/sky/clouds.glsl#L18-L83) · [Photon 中层云密度](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/include/sky/clouds/altocumulus.glsl)

**Photon Deck** 使用工程里 PhotonWeatherSky 的阴天底密度公式。**Photon Deck Relief** 让覆盖图改变低云厚度，从而在连续底层上保留起伏。**Middle Cloud Altitude / Thickness / Coverage / Size / Detail** 调节中层密度。示例中层高度与厚度已按 Unity 网格尺度调整。默认阴天天气下，低云和中层云负责覆盖，Congestus 受低云权重抑制。

示例有 15 × 15 块和四级屏幕空间 LOD，有限云域的外缘淡出。GPU 回读在四种采样步长下检查内部 XZ 采样列，每列均有采样点达到等值面密度。

## 世界坐标俯视云海

打开 `Assets/MeshCloud/Photon World Weather.unity`。默认机位从 58° 正交俯视 1,920 × 1,920 的云域。**Weather Scale** 控制低频天气区尺度，**Thin Deck Thickness** 与 **Deck Thickness Variation** 控制薄云和厚云的落差。覆盖图和 Worley 在区域内部继续塑造云团。

**Deck Core Height** 定位保护的低云核心。核心吸附到所有 LOD 都会采样的内部水平面，并保持在 **Photon Iso Density** 之上。侵蚀只修改核心以外的轮廓。覆盖验收范围为云域外缘淡出区以内的 XZ 采样列。

**Convection** 独立控制高云。高云保留 Photon Congestus 的覆盖峰值、垂直风切变、顶部收窄和 Swirley 侵蚀，出现位置由另一组低频世界 XZ 噪声掩模决定。高云与低云使用同一张密度纹理并取最大值后提取等值面。相机平移只改变 LOD，天气区仍留在原世界坐标。 [Photon Congestus 密度函数](https://github.com/sixthsurge/photon/blob/2a3d502c17d2e310412c717be47241f014cba7fc/shaders/include/sky/clouds/cumulus_congestus.glsl#L33-L117)

## 网格生成

高低精度块从同一张 GPU 三维密度纹理读取采样值。四级采样步长依次为 1、2、4、8。每个粗块只在相邻细块所在的面生成 2:1 过渡单元。普通单元使用 Transvoxel 的 256 种构型，过渡单元按同一面上的 3 × 3 细采样查 512 种构型。过渡面保留细侧顶点，并对粗侧顶点应用和普通单元一致的切向位移。所有顶点的法线都由全局密度梯度插值获得。

参考 ComputeMarchingCubes，ComputeShader 直接写入 Unity Mesh 的顶点与索引缓冲。运行时无 CPU 回读。当前示例对每个块按查找表的最坏情况分配容量，未用索引归零为退化三角形。云团示例使用 3 × 3 块、分辨率 32 和单个细块，网格缓冲约占 32 MiB。渲染使用带深度写入的风格化云表面。

## 云光照

默认使用分档云光照。片元从云表面向内偏移，再沿太阳方向和局部上方向分别采样密度纹理，估计直射光与环境光的遮蔽。光照按阈值选用 0%、40% 或 100% 的直射色权重，并在 sRGB 中混色。棋盘格像素交替降低光照能量，让相邻色阶在阈值附近交错。大气混色使用视空间深度平方，分成 0%、25%、50%、75% 四档。

在材质上调节 **Sunlit Cloud**、**Toon Ambient** 和 **Distance Color** 可以改变三种输入色。**Checkerboard Energy Offset** 设为 0 可关闭抖动，**Toon Lighting** 可切换回平滑光照。运行时可由天气或日夜控制器驱动材质的这三种输入色。当前材质在可见云表面使用 5 次直射和 3 次环境密度采样，使用支持线性过滤和读写的 R32 浮点三维纹理。

Ryan Juckett 的 GDC 分享在二维云层上对透射率和积分光照进行风格化。这里将光照分档、抖动与大气混色移植到三维等值面，云的轮廓由现有密度阈值和 Transvoxel 网格产生。 [GDC 2026 云渲染，第 58–63 页](https://www.hypersect.com/gdc2026/GDC_2026_NeversEnd.pdf#page=58)

## 验证与来源

Unity 菜单 **Tools → Mesh Cloud → Validate Transvoxel Seams** 会回读 GPU 三角形，检查闭合边、绕序、多个 LOD 布局、等距相机平移和缩放，以及关闭缝合的对照。Congestus 测试覆盖了三个 2:1 接缝和低云覆盖对高云的抑制。

- [ComputeMarchingCubes](https://github.com/keijiro/ComputeMarchingCubes/tree/730eaff5ca5127ce53d6ec6cd974bf0beeeac757) 提供 ComputeShader 直写 Mesh 缓冲的参考，采用 Unlicense。
- [Eric Lengyel 的 Transvoxel 数据表](https://github.com/EricLengyel/Transvoxel/tree/51a494f03c5b024cd153b596bcc7152eb3cc93a6) 采用 MIT 许可。使用 `python Assets/MeshCloud/Editor/BuildTransvoxelCases.py <Transvoxel.cpp路径>` 可重新生成 GPU 查找表。
